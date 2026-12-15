// The remotes already checked before a first push (can anyone read them without signing in?), so
// the warning comes once per remote. Kept in app data (git-remotes.json), never in the project.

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
    /// <summary>Forgets every remote, so each is checked again before its next push.</summary>
    void Forget();
    IReadOnlyList<string> Checked { get; }
}

public sealed class GitRemoteMemory : IGitRemoteMemory
{
    private sealed class Store
    {
        public List<string> Checked { get; set; } = [];
    }

    private readonly string _path;
    private readonly object _gate = new();
    private readonly List<string> _checked;

    public GitRemoteMemory() : this(null) { }

    internal GitRemoteMemory(string? path)
    {
        _path = path ?? Path.Combine(UserDataFolder.FullPath, "git-remotes.json");
        _checked = ProjectLocalConfig.TryReadJson<Store>(_path).Value?.Checked.Where(s => !string.IsNullOrWhiteSpace(s)).ToList() ?? [];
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
            File.WriteAllText(_path, JsonSerializer.Serialize(new Store { Checked = _checked }, ProjectLocalConfig.JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* kept for this session */ }
    }
}
