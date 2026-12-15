// A record of every git command ThIDE runs (the Git log panel shows it): when, for which operation,
// the command line, how it ended, how long it took and what it wrote. Kept in memory only, in a ring
// buffer of fixed size, so a long session cannot grow it without bound.
//
// Nothing secret goes in: user names and passwords written into addresses, access tokens of the
// common hosting services, Authorization headers, the askpass bridge's tokens and whatever the user
// typed into a sign-in window of the running operation are replaced by "***" before a record is kept.

using System.Text;
using System.Text.RegularExpressions;

namespace Therion.Vcs;

/// <summary>One git command ThIDE ran.</summary>
/// <param name="Operation">The ThIDE operation it belonged to ("Sync", "Fetch"…), or null for a
/// background run (status, history).</param>
/// <param name="Folder">Where it ran (the repository, or a neutral folder for clone and global settings).</param>
/// <param name="Arguments">git's arguments, credentials removed.</param>
/// <param name="Output">The start of what it wrote to standard output (text; binary output is noted, not kept).</param>
/// <param name="Error">What it wrote to standard error (its messages and progress).</param>
public sealed record GitCommandRecord(
    long Id,
    DateTimeOffset Started,
    string? Operation,
    string Folder,
    IReadOnlyList<string> Arguments,
    int ExitCode,
    TimeSpan Duration,
    string Output,
    string Error,
    bool Background,
    bool TimedOut = false,
    bool Cancelled = false,
    string? StartError = null,
    bool OutputTruncated = false)
{
    public bool Failed => ExitCode != 0 || TimedOut || Cancelled || StartError is not null;

    /// <summary>git's command (<c>status</c>, <c>show</c>…): the first argument that is not an option
    /// (nor the value of <c>-c</c> or <c>-C</c>); "git" when there is none.</summary>
    public string Subcommand
    {
        get
        {
            for (int i = 0; i < Arguments.Count; i++)
            {
                var a = Arguments[i];
                if (a is "-c" or "-C") { i++; continue; }
                if (a.Length == 0 || a[0] == '-') continue;
                return a;
            }
            return "git";
        }
    }

    /// <summary>The command as one line, for showing and copying: <c>git status --porcelain=v2</c>.</summary>
    public string CommandLine => "git " + string.Join(' ', Arguments.Select(Quote));

    private static string Quote(string a) =>
        a.Length == 0 ? "''" : a.IndexOfAny([' ', '\t', '"', '\'', '\n']) < 0 ? a : "'" + a.Replace("'", "'\\''") + "'";
}

public sealed class GitCommandLog
{
    /// <summary>How many records are kept by default (the oldest go first).</summary>
    public const int DefaultCapacity = 500;
    /// <summary>How much of a command's standard output is kept, in characters.</summary>
    public const int MaxOutputChars = 4000;
    /// <summary>How much of a command's standard error is kept, in characters.</summary>
    public const int MaxErrorChars = 8000;

    private static readonly AsyncLocal<string?> CurrentOperation = new();

    private readonly object _gate = new();
    private readonly GitCommandRecord?[] _ring;
    private int _next;
    private int _count;
    private long _ids;

    public GitCommandLog(int capacity = DefaultCapacity)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        _ring = new GitCommandRecord?[capacity];
    }

    public int Capacity => _ring.Length;

    /// <summary>Secrets of the moment (the askpass tokens, what the user typed) to keep out of records.</summary>
    public Func<IEnumerable<string>>? KnownSecrets { get; set; }

    /// <summary>Raised after a record was added (on the thread that ran git).</summary>
    public event EventHandler<GitCommandRecord>? Added;
    /// <summary>Raised after <see cref="Clear"/>.</summary>
    public event EventHandler? Cleared;

    /// <summary>
    /// Names the ThIDE operation the git commands started inside the returned scope belong to (it flows
    /// with async calls). Disposing it restores the previous name.
    /// </summary>
    public static IDisposable BeginOperation(string name)
    {
        var previous = CurrentOperation.Value;
        CurrentOperation.Value = name;
        return new Restore(previous);
    }

    /// <summary>The operation named by the innermost <see cref="BeginOperation"/> around the caller.</summary>
    public static string? Operation => CurrentOperation.Value;

    private sealed class Restore(string? previous) : IDisposable
    {
        public void Dispose() => CurrentOperation.Value = previous;
    }

    /// <summary>The records, oldest first.</summary>
    public IReadOnlyList<GitCommandRecord> Snapshot()
    {
        lock (_gate)
        {
            var list = new List<GitCommandRecord>(_count);
            var start = (_next - _count + _ring.Length) % _ring.Length;
            for (int i = 0; i < _count; i++) list.Add(_ring[(start + i) % _ring.Length]!);
            return list;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            Array.Clear(_ring);
            _next = 0;
            _count = 0;
        }
        Cleared?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Records one run (credentials removed, output cut to size).</summary>
    public GitCommandRecord Add(DateTimeOffset started, string folder, IReadOnlyList<string> args, GitResult result, TimeSpan duration,
        bool background, IEnumerable<string>? extraSecrets = null)
    {
        var secrets = (KnownSecrets?.Invoke() ?? []).Concat(extraSecrets ?? []).Where(s => !string.IsNullOrEmpty(s) && s.Length >= 3).Distinct().ToList();
        var (output, truncated) = OutputText(result.Output);
        GitCommandRecord record;
        lock (_gate)
        {
            record = new GitCommandRecord(++_ids, started, CurrentOperation.Value, folder,
                args.Select(a => GitRedaction.Redact(a, secrets)).ToList(), result.ExitCode, duration,
                GitRedaction.Redact(output, secrets), GitRedaction.Redact(Cut(result.Error, MaxErrorChars), secrets), background,
                result.TimedOut, result.Cancelled, result.StartError is null ? null : GitRedaction.Redact(result.StartError, secrets), truncated);
            _ring[_next] = record;
            _next = (_next + 1) % _ring.Length;
            if (_count < _ring.Length) _count++;
        }
        Added?.Invoke(this, record);
        return record;
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max] + "\n…";

    /// <summary>Standard output as text to keep: NUL separators shown as line breaks; bytes that are not
    /// text (a binary file shown by git) are not kept.</summary>
    internal static (string Text, bool Truncated) OutputText(byte[] output)
    {
        if (output.Length == 0) return ("", false);
        var take = Math.Min(output.Length, MaxOutputChars * 2);
        var text = Encoding.UTF8.GetString(output, 0, take);
        var control = text.Count(c => c < ' ' && c is not '\n' and not '\r' and not '\t' and not '\0');
        if (control > text.Length / 20) return ($"<{output.Length} bytes>", false);
        text = text.Replace('\0', '\n');
        var truncated = output.Length > take || text.Length > MaxOutputChars;
        return (truncated ? text[..Math.Min(text.Length, MaxOutputChars)] + "\n…" : text, truncated);
    }

    /// <summary>The records as plain text, for the clipboard.</summary>
    public static string Format(IEnumerable<GitCommandRecord> records, bool withOutput = true)
    {
        var sb = new StringBuilder();
        foreach (var r in records)
        {
            sb.Append(r.Started.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture))
              .Append("  ").Append(r.Operation ?? (r.Background ? "background" : "git " + r.Subcommand))
              .Append("  exit ").Append(r.TimedOut ? "timeout" : r.Cancelled ? "cancelled" : r.StartError is not null ? "not started" : r.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture))
              .Append("  ").Append(((int)r.Duration.TotalMilliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(" ms\n")
              .Append("  ").Append(r.CommandLine).Append('\n')
              .Append("  in ").Append(r.Folder).Append('\n');
            if (r.StartError is { } se) sb.Append("  ").Append(se).Append('\n');
            if (withOutput)
            {
                if (r.Error.Trim().Length > 0) AppendBlock(sb, "stderr", r.Error);
                if (r.Output.Trim().Length > 0) AppendBlock(sb, "stdout", r.Output);
            }
        }
        return sb.ToString();
    }

    private static void AppendBlock(StringBuilder sb, string name, string text)
    {
        sb.Append("  ").Append(name).Append(":\n");
        foreach (var line in text.TrimEnd().Replace("\r\n", "\n").Split('\n')) sb.Append("    ").Append(line).Append('\n');
    }
}

/// <summary>Takes credentials out of text that is shown or kept.</summary>
public static class GitRedaction
{
    public const string Mask = "***";

    // scheme://user:password@host or scheme://token@host
    private static readonly Regex UserInfo = new(@"(?<scheme>\b[a-zA-Z][a-zA-Z0-9+.\-]*://)(?<info>[^/\s@'""]+)@",
        RegexOptions.CultureInvariant);
    // Tokens of the common hosting services, wherever they appear.
    private static readonly Regex Tokens = new(
        @"\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|glpat-[A-Za-z0-9_\-]{20,}|ATBB[A-Za-z0-9]{20,})\b",
        RegexOptions.CultureInvariant);
    // An Authorization header (git -c http.extraHeader="Authorization: Basic …").
    private static readonly Regex Authorization = new(@"(?i)(authorization:\s*(?:basic|bearer|token)\s+)\S+",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// <paramref name="text"/> with credentials replaced by <see cref="Mask"/>: a password written into
    /// an address (the user name stays), a long user part that is a token, the access tokens of GitHub,
    /// GitLab and Bitbucket, Authorization headers, and every one of <paramref name="secrets"/>.
    /// </summary>
    public static string Redact(string text, IReadOnlyCollection<string>? secrets = null)
    {
        if (string.IsNullOrEmpty(text)) return text;
        if (secrets is not null)
            foreach (var s in secrets.OrderByDescending(s => s.Length))
                if (!string.IsNullOrEmpty(s)) text = text.Replace(s, Mask, StringComparison.Ordinal);
        text = UserInfo.Replace(text, m =>
        {
            var info = m.Groups["info"].Value;
            var colon = info.IndexOf(':');
            if (colon >= 0) return m.Groups["scheme"].Value + info[..colon] + ":" + Mask + "@";
            return m.Groups["scheme"].Value + (LooksLikeToken(info) ? Mask : info) + "@";
        });
        text = Tokens.Replace(text, Mask);
        text = Authorization.Replace(text, m => m.Groups[1].Value + Mask);
        return text;
    }

    /// <summary>A user part of an address that is long and random-looking: a token used as the user name.</summary>
    private static bool LooksLikeToken(string user) =>
        user != Mask && user.Length >= 20 && user.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '%');
}
