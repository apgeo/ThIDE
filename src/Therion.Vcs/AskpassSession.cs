// Answers git's and ssh's questions for the askpass bridge so that one ThIDE operation asks the user
// at most once for the same thing.
//
// Without a credential helper git forgets a user name and password when the command that asked for
// them ends, and ssh forgets a key passphrase the same way. One ThIDE operation often runs several
// network commands (Sync: fetch, then push; after a rejected push, fetch and push again), so each of
// them asked again. And git asks for an HTTP sign-in in two questions, user name then password, so the
// user saw two windows for one sign-in.
//
// Here:
//  - "Username for '<url>': " is answered with one sign-in window (user name and password together);
//    git's "Password for '<scheme>://<user>@<host>': " that follows is answered from it, unseen;
//  - while an operation is open (BeginOperation), an answer git or ssh accepted (the run that used it
//    succeeded) is given again when the same question comes back, without asking; when the operation
//    ends, every answer is dropped. An answer given to a run that failed is never given again (a wrong
//    passphrase is asked for again, as ssh intends);
//  - yes/no questions (an unknown host key) are always shown.
// Nothing is written anywhere: remembering between operations is the job of git's credential helper.

using System.Text.RegularExpressions;

namespace Therion.Vcs;

/// <summary>An HTTP sign-in git needs.</summary>
/// <param name="Url">Where (as git names it, without a user name), e.g. <c>https://example.org</c>.</param>
/// <param name="UserName">The user name when the address already names one (then only the password is asked).</param>
public sealed record SignInRequest(string Url, string? UserName);

/// <summary>The user's answer to a sign-in.</summary>
/// <param name="Remember">The user asked git's credential helper to keep it (see <see cref="CredentialHelperChoice"/>).</param>
public sealed record SignInAnswer(string UserName, string Password, CredentialHelperChoice? Remember = null);

/// <summary>A sign-in a run accepted, which the user asked to keep with a credential helper.</summary>
public sealed record AcceptedSignIn(string Url, string UserName, string Password, CredentialHelperChoice Remember);

public sealed class AskpassSession
{
    // git's own prompts (credential.c): not translated, so they can be read.
    private static readonly Regex UserPrompt = new(@"^Username for '(?<url>[^']+)':\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex PasswordPrompt = new(@"^Password for '(?<url>[^']+)':\s*$", RegexOptions.CultureInvariant);

    private readonly Func<AskpassPrompt, CancellationToken, Task<string?>> _ask;
    private readonly Func<SignInRequest, CancellationToken, Task<SignInAnswer?>>? _signIn;
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _accepted = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _tentative = new(StringComparer.Ordinal);
    private readonly List<(SignInRequest Request, SignInAnswer Answer)> _tentativeSignIns = [];
    private readonly List<AcceptedSignIn> _toRemember = [];
    private (string PasswordUrl, string Password)? _pendingPassword;
    private SignInAnswer? _pendingAnswer;
    private int _operations;
    private int _shown;

    /// <param name="ask">Shows one question word for word; null when the user cancelled.</param>
    /// <param name="signIn">Shows the sign-in window (user name and password); null to ask git's two
    /// questions one by one through <paramref name="ask"/>.</param>
    public AskpassSession(Func<AskpassPrompt, CancellationToken, Task<string?>> ask,
        Func<SignInRequest, CancellationToken, Task<SignInAnswer?>>? signIn = null)
    {
        _ask = ask;
        _signIn = signIn;
    }

    /// <summary>How many times the user was asked something (windows shown), since the start.</summary>
    public int ShownCount => Volatile.Read(ref _shown);

    /// <summary>An operation is open: accepted answers are given again until it ends.</summary>
    public bool InOperation { get { lock (_gate) return _operations > 0; } }

    /// <summary>
    /// Opens an operation (they may nest): until the returned object is disposed, an answer a run
    /// accepted is given again without asking. Disposing the last one drops every answer.
    /// </summary>
    public IDisposable BeginOperation()
    {
        lock (_gate) _operations++;
        return new Scope(this);
    }

    private sealed class Scope(AskpassSession session) : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) session.EndOperation();
        }
    }

    private void EndOperation()
    {
        lock (_gate)
        {
            if (--_operations > 0) return;
            _operations = 0;
            ForgetAll();
        }
    }

    private void ForgetAll()
    {
        _accepted.Clear();
        _tentative.Clear();
        _tentativeSignIns.Clear();
        _pendingPassword = null;
        _pendingAnswer = null;
    }

    /// <summary>A run that may ask is about to start (the runner calls this).</summary>
    public void RunStarting()
    {
        lock (_gate)
        {
            _tentative.Clear();
            _tentativeSignIns.Clear();
        }
    }

    /// <summary>
    /// A run that may ask has ended: what it was told is kept for the rest of the operation when it
    /// succeeded, and forgotten when it failed (the runner calls this).
    /// </summary>
    public void RunEnded(bool succeeded)
    {
        lock (_gate)
        {
            if (succeeded)
            {
                if (_operations > 0) foreach (var (k, v) in _tentative) _accepted[k] = v;
                foreach (var (request, answer) in _tentativeSignIns)
                    if (answer.Remember is { } remember)
                        _toRemember.Add(new AcceptedSignIn(request.Url, answer.UserName, answer.Password, remember));
            }
            _tentative.Clear();
            _tentativeSignIns.Clear();
            _pendingPassword = null;
            _pendingAnswer = null;
        }
    }

    /// <summary>The sign-ins that worked and that the user asked to keep, once each (then forgotten here).</summary>
    public IReadOnlyList<AcceptedSignIn> TakeSignInsToRemember()
    {
        lock (_gate)
        {
            var list = _toRemember.ToList();
            _toRemember.Clear();
            return list;
        }
    }

    /// <summary>The secrets the user typed that this session still holds (to keep out of logs).</summary>
    public IReadOnlyList<string> KnownSecrets()
    {
        lock (_gate)
        {
            var list = new List<string>();
            foreach (var (k, v) in _accepted.Concat(_tentative))
                if (new AskpassPrompt(k).IsSecret && v.Length > 0) list.Add(v);
            if (_pendingPassword is { } p && p.Password.Length > 0) list.Add(p.Password);
            return list;
        }
    }

    /// <summary>Answers one question (the askpass server calls this, one question at a time).</summary>
    public async Task<string?> AnswerAsync(AskpassPrompt prompt, CancellationToken ct)
    {
        var key = prompt.Text.Trim();
        if (prompt.IsConfirmation) return await ShowAsync(prompt, ct).ConfigureAwait(false);

        lock (_gate)
        {
            if (_accepted.TryGetValue(key, out var known)) return Tentative(key, known);
            if (PasswordPrompt.Match(key) is { Success: true } pm && _pendingPassword is { } pending
                && string.Equals(pending.PasswordUrl, pm.Groups["url"].Value, StringComparison.Ordinal))
            {
                _pendingPassword = null;
                if (_pendingAnswer is { } a) _tentativeSignIns.Add((new SignInRequest(StripUser(pm.Groups["url"].Value).Url, a.UserName), a));
                _pendingAnswer = null;
                return Tentative(key, pending.Password);
            }
        }

        if (_signIn is not null)
        {
            if (UserPrompt.Match(key) is { Success: true } um)
            {
                var url = um.Groups["url"].Value;
                Interlocked.Increment(ref _shown);
                var answer = await _signIn(new SignInRequest(url, null), ct).ConfigureAwait(false);
                if (answer is null) return null;
                lock (_gate)
                {
                    _pendingPassword = (WithUser(url, answer.UserName), answer.Password);
                    _pendingAnswer = answer;
                    return Tentative(key, answer.UserName);
                }
            }
            if (PasswordPrompt.Match(key) is { Success: true } pm2)
            {
                var (url, user) = StripUser(pm2.Groups["url"].Value);
                Interlocked.Increment(ref _shown);
                var answer = await _signIn(new SignInRequest(url, user), ct).ConfigureAwait(false);
                if (answer is null) return null;
                lock (_gate)
                {
                    _tentativeSignIns.Add((new SignInRequest(url, user ?? answer.UserName), answer));
                    return Tentative(key, answer.Password);
                }
            }
        }

        var text = await ShowAsync(prompt, ct).ConfigureAwait(false);
        if (text is null) return null;
        lock (_gate) return Tentative(key, text);
    }

    private string Tentative(string key, string value)
    {
        _tentative[key] = value;
        return value;
    }

    private Task<string?> ShowAsync(AskpassPrompt prompt, CancellationToken ct)
    {
        Interlocked.Increment(ref _shown);
        return _ask(prompt, ct);
    }

    /// <summary>The address git names in its password question once it knows the user name
    /// (credential.c: <c>protocol://user@host/path</c>).</summary>
    public static string WithUser(string url, string user)
    {
        var at = url.IndexOf("://", StringComparison.Ordinal);
        return at < 0 ? user + "@" + url : url[..(at + 3)] + user + "@" + url[(at + 3)..];
    }

    /// <summary>The address without its user name, and the user name (null when there is none).</summary>
    public static (string Url, string? User) StripUser(string url)
    {
        var at = url.IndexOf("://", StringComparison.Ordinal);
        var rest = at < 0 ? url : url[(at + 3)..];
        var slash = rest.IndexOf('/');
        var authority = slash < 0 ? rest : rest[..slash];
        var userEnd = authority.LastIndexOf('@');
        if (userEnd < 0) return (url, null);
        var user = authority[..userEnd];
        var stripped = (at < 0 ? "" : url[..(at + 3)]) + rest[(userEnd + 1)..];
        return (stripped, user);
    }
}
