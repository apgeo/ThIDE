// Comparing two versions of a file in a program the user prefers (TortoiseGitMerge, WinMerge, Beyond
// Compare, Meld, KDiff3, VS Code, git's own configured diff tool, or any command line with {left} and
// {right} in it). This file finds the known programs in their usual install folders and on PATH,
// builds the argument list (never a shell line), and keeps the older versions in private temporary
// files that are removed again.
//
// A program is never taken from the project folder: only absolute install folders and PATH entries
// that are absolute and outside the project are searched, and the program runs in the temporary
// folder, not in the project.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Therion.Build.Automation;

namespace Therion.Vcs;

/// <summary>The two files to compare and what to call them.</summary>
public sealed record CompareFiles(string Left, string Right, string LeftTitle, string RightTitle, bool LeftReadOnly = true);

/// <summary>A compare program ThIDE knows: how to find it and how to hand it two files.</summary>
/// <param name="Id">Stable id kept in the settings (<c>meld</c>, <c>winmerge</c>…).</param>
/// <param name="Name">Its product name.</param>
/// <param name="Arguments">The argument template: each item is one argument, with {left}, {right},
/// {leftTitle} and {rightTitle} replaced.</param>
public sealed record KnownCompareTool(string Id, string Name, IReadOnlyList<string> Arguments);

/// <summary>A compare program found on this computer.</summary>
public sealed record FoundCompareTool(KnownCompareTool Tool, string Path);

public static class ExternalCompare
{
    /// <summary>The settings id of "git's configured diff tool" (<c>git difftool</c>).</summary>
    public const string GitDifftoolId = "git-difftool";
    /// <summary>The settings id of a command line the user wrote.</summary>
    public const string CustomId = "custom";

    public static readonly IReadOnlyList<string> Placeholders = ["{left}", "{right}", "{leftTitle}", "{rightTitle}"];

    /// <summary>The programs ThIDE looks for, in the order they are offered.</summary>
    public static IReadOnlyList<KnownCompareTool> Known(bool windows) =>
    [
        new("tortoisegitmerge", "TortoiseGitMerge", ["/base:{left}", "/mine:{right}", "/basename:{leftTitle}", "/minename:{rightTitle}", "/readonly:base"]),
        new("tortoisemerge", "TortoiseMerge", ["/base:{left}", "/mine:{right}", "/basename:{leftTitle}", "/minename:{rightTitle}"]),
        new("winmerge", "WinMerge", ["/e", "/u", "/wl", "/dl", "{leftTitle}", "/dr", "{rightTitle}", "{left}", "{right}"]),
        new("beyondcompare", "Beyond Compare", windows
            ? ["{left}", "{right}", "/lefttitle={leftTitle}", "/righttitle={rightTitle}", "/leftreadonly"]
            : ["{left}", "{right}", "-lefttitle={leftTitle}", "-righttitle={rightTitle}", "-leftreadonly"]),
        new("meld", "Meld", ["--label={leftTitle}", "--label={rightTitle}", "{left}", "{right}"]),
        new("kdiff3", "KDiff3", ["{left}", "{right}", "--L1", "{leftTitle}", "--L2", "{rightTitle}"]),
        // --wait: the command stays until the diff window is closed, so the files it shows are kept until then.
        new("vscode", "Visual Studio Code", ["--new-window", "--wait", "--diff", "{left}", "{right}"]),
    ];

    /// <summary>Install folders and program names of a known tool, by operating system.</summary>
    /// <param name="programFiles">%ProgramFiles%, %ProgramFiles(x86)% and %LocalAppData%\Programs (Windows).</param>
    public static IEnumerable<string> CandidatePaths(string id, bool windows, bool mac, IReadOnlyList<string> programFiles, string home)
    {
        if (windows)
        {
            string[] relative = id switch
            {
                "tortoisegitmerge" => [@"TortoiseGit\bin\TortoiseGitMerge.exe"],
                "tortoisemerge" => [@"TortoiseSVN\bin\TortoiseMerge.exe"],
                "winmerge" => [@"WinMerge\WinMergeU.exe"],
                "beyondcompare" => [@"Beyond Compare 5\BCompare.exe", @"Beyond Compare 4\BCompare.exe", @"Beyond Compare 3\BCompare.exe"],
                "meld" => [@"Meld\Meld.exe"],
                "kdiff3" => [@"KDiff3\kdiff3.exe", @"KDiff3\bin\kdiff3.exe"],
                "vscode" => [@"Microsoft VS Code\Code.exe"],
                _ => [],
            };
            foreach (var root in programFiles)
                if (!string.IsNullOrEmpty(root))
                    foreach (var r in relative) yield return Path.Combine(root, r.Replace('\\', Path.DirectorySeparatorChar));
            yield break;
        }
        if (mac)
        {
            string[] apps = id switch
            {
                "beyondcompare" => ["/Applications/Beyond Compare.app/Contents/MacOS/bcomp"],
                "meld" => ["/Applications/Meld.app/Contents/MacOS/Meld"],
                "kdiff3" => ["/Applications/kdiff3.app/Contents/MacOS/kdiff3"],
                "vscode" => ["/Applications/Visual Studio Code.app/Contents/Resources/app/bin/code"],
                _ => [],
            };
            foreach (var a in apps)
            {
                yield return a;
                if (home.Length > 0) yield return Path.Combine(home, a.TrimStart('/'));
            }
            foreach (var name in ProgramNames(id, windows: false))
                foreach (var dir in new[] { "/opt/homebrew/bin", "/usr/local/bin" }) yield return Path.Combine(dir, name);
            yield break;
        }
        foreach (var name in ProgramNames(id, windows: false))
            foreach (var dir in new[] { "/usr/bin", "/usr/local/bin", "/snap/bin", "/var/lib/flatpak/exports/bin" })
                yield return Path.Combine(dir, name);
    }

    /// <summary>The program's file names as found on PATH.</summary>
    public static IEnumerable<string> ProgramNames(string id, bool windows)
    {
        string[] names = id switch
        {
            "tortoisegitmerge" => ["TortoiseGitMerge"],
            "tortoisemerge" => ["TortoiseMerge"],
            "winmerge" => ["WinMergeU"],
            "beyondcompare" => windows ? ["BCompare"] : ["bcompare", "bcomp"],
            "meld" => ["meld"],
            "kdiff3" => ["kdiff3"],
            "vscode" => windows ? ["Code"] : ["code", "codium"],
            _ => [],
        };
        return windows ? names.Select(n => n + ".exe") : names;
    }

    /// <summary>
    /// The known tools on this computer: the first existing candidate path of each, else the first match
    /// on <paramref name="pathDirectories"/> (absolute entries only, none inside <paramref name="projectFolder"/>).
    /// </summary>
    public static IReadOnlyList<FoundCompareTool> Detect(Func<string, bool> fileExists, IEnumerable<string> pathDirectories,
        string? projectFolder, bool windows, bool mac, IReadOnlyList<string> programFiles, string home)
    {
        var dirs = SafeDirectories(pathDirectories, projectFolder).ToList();
        var found = new List<FoundCompareTool>();
        foreach (var tool in Known(windows))
        {
            var path = CandidatePaths(tool.Id, windows, mac, programFiles, home).FirstOrDefault(p => !Inside(p, projectFolder) && fileExists(p))
                       ?? dirs.SelectMany(d => ProgramNames(tool.Id, windows).Select(n => Path.Combine(d, n))).FirstOrDefault(fileExists);
            if (path is not null) found.Add(new FoundCompareTool(tool, path));
        }
        return found;
    }

    /// <summary>The PATH entries a program may be taken from: absolute, and not the project or inside it.</summary>
    public static IEnumerable<string> SafeDirectories(IEnumerable<string> pathDirectories, string? projectFolder)
    {
        foreach (var d in pathDirectories)
        {
            if (string.IsNullOrWhiteSpace(d)) continue;
            string full;
            try
            {
                if (!Path.IsPathFullyQualified(d)) continue;
                full = Path.GetFullPath(d);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            if (Inside(full, projectFolder)) continue;
            yield return full;
        }
    }

    /// <summary><paramref name="path"/> is <paramref name="folder"/> or inside it.</summary>
    public static bool Inside(string path, string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return false;
        var cmp = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var f = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var p = Path.GetFullPath(path);
        return p.Equals(f, cmp) || p.StartsWith(f + Path.DirectorySeparatorChar, cmp) || p.StartsWith(f + Path.AltDirectorySeparatorChar, cmp);
    }

    /// <summary>
    /// The full path of the program a custom command names: a full path as given (when it exists and is
    /// not in the project), a bare name looked up in the safe PATH entries (with .exe on Windows when it
    /// has no extension). A relative path with a folder in it is refused: it would depend on where the
    /// program starts. Null when nothing usable is found.
    /// </summary>
    public static string? ResolveProgram(string program, IEnumerable<string> pathDirectories, string? projectFolder,
        Func<string, bool> fileExists, bool windows)
    {
        var name = program.Trim();
        if (name.Length == 0) return null;
        if (Path.IsPathFullyQualified(name)) return !Inside(name, projectFolder) && fileExists(name) ? name : null;
        if (name.IndexOfAny(['/', '\\']) >= 0) return null;
        var file = windows && !Path.HasExtension(name) ? name + ".exe" : name;
        return SafeDirectories(pathDirectories, projectFolder).Select(d => Path.Combine(d, file)).FirstOrDefault(fileExists);
    }

    /// <summary>
    /// Splits a command line the user wrote into the program and its arguments: spaces separate, double
    /// or single quotes group (and are removed), a backslash is kept as it is (Windows paths).
    /// </summary>
    public static IReadOnlyList<string> SplitCommandLine(string line)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        char quote = '\0';
        var any = false;
        foreach (var c in line)
        {
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
                else sb.Append(c);
                continue;
            }
            if (c is '"' or '\'') { quote = c; any = true; continue; }
            if (char.IsWhiteSpace(c))
            {
                if (sb.Length > 0 || any) { parts.Add(sb.ToString()); sb.Clear(); any = false; }
                continue;
            }
            sb.Append(c);
        }
        if (quote != '\0') throw new FormatException("A quote is not closed.");
        if (sb.Length > 0 || any) parts.Add(sb.ToString());
        return parts;
    }

    /// <summary>A custom command line has a program and both {left} and {right}.</summary>
    public static string? CheckCustom(string line)
    {
        IReadOnlyList<string> parts;
        try { parts = SplitCommandLine(line); }
        catch (FormatException ex) { return ex.Message; }
        if (parts.Count == 0) return "No program.";
        var rest = string.Join(' ', parts.Skip(1));
        if (!rest.Contains("{left}", StringComparison.Ordinal) || !rest.Contains("{right}", StringComparison.Ordinal))
            return "The command needs {left} and {right}.";
        return null;
    }

    /// <summary>The arguments for <paramref name="template"/> with the placeholders filled in (one argument
    /// stays one argument, whatever spaces the file names hold).</summary>
    public static IReadOnlyList<string> Arguments(IReadOnlyList<string> template, CompareFiles files) =>
        template.Select(t => t
            .Replace("{leftTitle}", files.LeftTitle, StringComparison.Ordinal)
            .Replace("{rightTitle}", files.RightTitle, StringComparison.Ordinal)
            .Replace("{left}", files.Left, StringComparison.Ordinal)
            .Replace("{right}", files.Right, StringComparison.Ordinal)).ToList();

    /// <summary>The process for a known tool found at <paramref name="tool"/>.</summary>
    public static ProcessSpec Build(FoundCompareTool tool, CompareFiles files, string workingDirectory) =>
        new(tool.Path, Arguments(tool.Tool.Arguments, files), WorkingDirectory: workingDirectory);

    /// <summary>The process for a custom command line (program first, then arguments with placeholders).</summary>
    /// <exception cref="FormatException">The line is not usable (<see cref="CheckCustom"/>).</exception>
    public static ProcessSpec BuildCustom(string commandLine, CompareFiles files, string workingDirectory)
    {
        if (CheckCustom(commandLine) is { } problem) throw new FormatException(problem);
        var parts = SplitCommandLine(commandLine);
        return new ProcessSpec(parts[0], Arguments(parts.Skip(1).ToList(), files), WorkingDirectory: workingDirectory);
    }

    /// <summary><c>git difftool</c> for one file: between two revisions, or a revision and the working file
    /// (<paramref name="right"/> null). Runs the user's <c>diff.tool</c> without asking.</summary>
    public static IReadOnlyList<string> DifftoolArgs(string left, string? right, string repoPath)
    {
        if (left.StartsWith('-') || right?.StartsWith('-') == true) throw new ArgumentException("Not a revision.");
        var args = new List<string> { "difftool", "--no-prompt", "--no-symlinks", left };
        if (right is not null) args.Add(right);
        args.Add("--");
        args.Add(GitOperations.Pathspec(repoPath));
        return args;
    }
}

/// <summary>
/// Older versions of files written for a compare program: in a folder only this user can open, made
/// read-only, named after the file and the revision. Removed on <see cref="Dispose"/>; folders left
/// behind (a compare program still open when ThIDE closed, or a run that ended without removing its
/// own) are removed by <see cref="RemoveOld"/>, never while the program that shows them still runs.
/// </summary>
public sealed class CompareTempFiles : IDisposable
{
    public const string Prefix = "thide-compare-";
    /// <summary>The file in the folder that names the compare program showing it (process id and start time).</summary>
    public const string OwnerFileName = ".owner";

    private readonly object _gate = new();
    private bool _disposed;

    public CompareTempFiles(string? root = null)
    {
        var parent = root ?? Path.GetTempPath();
        Folder = Path.Combine(parent, Prefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant());
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(Folder);
        else Directory.CreateDirectory(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public string Folder { get; }

    /// <summary>Writes <paramref name="content"/> as <c>&lt;name&gt;.&lt;label&gt;&lt;ext&gt;</c> (the extension kept, so
    /// the tool colours it as the same kind of file) and makes it read-only. Returns its full path.</summary>
    public string Write(string fileName, string label, byte[] content)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var name = Path.GetFileName(fileName);
            var ext = Path.GetExtension(name);
            var stem = Path.GetFileNameWithoutExtension(name);
            var safeLabel = new string(label.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
            var dir = Path.Combine(Folder, Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant());
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, stem + (safeLabel.Length > 0 ? "." + safeLabel : "") + ext);
            File.WriteAllBytes(path, content);
            File.SetAttributes(path, FileAttributes.ReadOnly);
            return path;
        }
    }

    /// <summary>
    /// Notes which process shows the files (its id and start time), so that a later
    /// <see cref="RemoveOld"/> leaves the folder alone while that process runs.
    /// </summary>
    public void SetOwner(int processId, DateTime startTimeUtc)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            File.WriteAllText(Path.Combine(Folder, OwnerFileName),
                processId.ToString(CultureInfo.InvariantCulture) + "\n" + startTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) + "\n");
        }
    }

    /// <summary>The process noted by <see cref="SetOwner"/> in <paramref name="folder"/>, or null.</summary>
    public static (int ProcessId, DateTime StartTimeUtc)? ReadOwner(string folder)
    {
        try
        {
            var path = Path.Combine(folder, OwnerFileName);
            if (!File.Exists(path)) return null;
            var lines = File.ReadAllLines(path);
            if (lines.Length >= 2
                && int.TryParse(lines[0], NumberStyles.None, CultureInfo.InvariantCulture, out var pid)
                && long.TryParse(lines[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                && ticks >= DateTime.MinValue.Ticks && ticks <= DateTime.MaxValue.Ticks)
                return (pid, new DateTime(ticks, DateTimeKind.Utc));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>Whether the process with this id and start time still runs (a new process that got the
    /// same id after it ended does not count).</summary>
    public static bool IsRunning(int processId, DateTime startTimeUtc)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(processId);
            if (p.HasExited) return false;
            // Start times are read with some rounding on some systems.
            return Math.Abs((p.StartTime.ToUniversalTime() - startTimeUtc).TotalSeconds) < 2;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            Delete(Folder);
        }
    }

    /// <summary>
    /// Removes compare folders under <paramref name="root"/> (default: the temp folder) older than
    /// <paramref name="age"/>, except those whose compare program (<see cref="SetOwner"/>) still runs.
    /// </summary>
    /// <param name="isRunning">Whether a process still runs (default: <see cref="IsRunning"/>; tests replace it).</param>
    public static int RemoveOld(TimeSpan age, string? root = null, Func<int, DateTime, bool>? isRunning = null)
    {
        var parent = root ?? Path.GetTempPath();
        var removed = 0;
        if (!Directory.Exists(parent)) return 0;
        isRunning ??= IsRunning;
        foreach (var dir in Directory.EnumerateDirectories(parent, Prefix + "*"))
        {
            try
            {
                if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(dir) < age) continue;
                if (ReadOwner(dir) is { } owner && isRunning(owner.ProcessId, owner.StartTimeUtc)) continue;
                Delete(dir);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return removed;
    }

    private static void Delete(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a tool still holds a file: RemoveOld gets it later */ }
    }
}
