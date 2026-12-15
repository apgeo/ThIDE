// The remotes already checked before a first push (can anyone read them without signing in?), so
// the warning comes once per remote, and what the check found, for the coordinates guard before
// every later push. Kept in app data (git-remotes.json), never in the project.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Therion.Workspace;

namespace ThIDE.Services;

public interface IGitRemoteMemory
{
    bool WasChecked(string url);
    void RememberChecked(string url);
    /// <summary>Whether the check found <paramref name="url"/> readable without signing in; null when not known.</summary>
    bool? IsPublic(string url);
    void RememberPublic(string url, bool isPublic);
    /// <summary>Forgets every remote, so each is checked again before its next push.</summary>
    void Forget();
    IReadOnlyList<string> Checked { get; }
}

public sealed class GitRemoteMemory : IGitRemoteMemory
{
    private sealed class Store
    {
        public List<string> Checked { get; set; } = [];
        public Dictionary<string, bool> Public { get; set; } = new(StringComparer.Ordinal);
    }

    private readonly string _path;
    private readonly object _gate = new();
    private readonly List<string> _checked;
    private readonly Dictionary<string, bool> _public;

    public GitRemoteMemory() : this(null) { }

    internal GitRemoteMemory(string? path)
    {
        _path = path ?? Path.Combine(UserDataFolder.FullPath, "git-remotes.json");
        var store = ProjectLocalConfig.TryReadJson<Store>(_path).Value;
        _checked = store?.Checked.Where(s => !string.IsNullOrWhiteSpace(s)).ToList() ?? [];
        _public = new Dictionary<string, bool>(store?.Public ?? [], StringComparer.Ordinal);
    }

    public bool? IsPublic(string url)
    {
        lock (_gate) return _public.TryGetValue(Key(url), out var p) ? p : null;
    }

    public void RememberPublic(string url, bool isPublic)
    {
        lock (_gate)
        {
            if (_public.TryGetValue(Key(url), out var known) && known == isPublic) return;
            _public[Key(url)] = isPublic;
            Save();
        }
    }

    public IReadOnlyList<string> Checked { get { lock (_gate) return _checked.ToList(); } }

    public bool WasChecked(string url)
    {
        lock (_gate) return _checked.Contains(Key(url), StringComparer.Ordinal);
    }

    public void RememberChecked(string url)
    {
        lock (_gate)
        {
            if (_checked.Contains(Key(url), StringComparer.Ordinal)) return;
            _checked.Add(Key(url));
            Save();
        }
    }

    public void Forget()
    {
        lock (_gate)
        {
            _checked.Clear();
            _public.Clear();
            Save();
        }
    }

    /// <summary>The address without a user name or token written into it: ThIDE stores no secrets.</summary>
    internal static string Key(string url)
    {
        var u = url.Trim();
        if (Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.UserInfo.Length > 0)
            return new UriBuilder(uri) { UserName = "", Password = "" }.Uri.AbsoluteUri;
        return u;
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(new Store { Checked = _checked, Public = _public }, ProjectLocalConfig.JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* kept for this session */ }
    }
}
