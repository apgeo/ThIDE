// Makes a copy of a project (say, the files of an old commit, written into a temporary folder) safe to
// compile: whatever its configuration says, Therion writes only inside the copy and starts no program
// the project names unless the caller allows it.
//  - `export … -o <path>`: a path that leaves the copy (absolute, or through ../) is replaced by one in a
//    folder of the copy, and reported. Paths are read with both separators, whatever the platform.
//  - `system` commands, and the lines of a therion.ini beside the configuration that name programs or
//    their options, are listed; Apply leaves them out unless told to run them. Its `tmp-path` always
//    goes: Therion deletes that folder with everything in it when it ends.
//  - `source`, `input`, `import`: a full path into the original project is turned into the copy's own
//    file (else today's file would be read as if it were the old one). A file outside the project is read
//    where it is, and reported; a configuration fragment out there is copied in first, because it can
//    export and run commands as well.
//  - what the copy lacks is listed with the command that needs it, and never read from today's project.
// The copy must hold no symbolic links: every check here is on the path as written.

using System.Text;

namespace Therion.Build.Isolation;

/// <summary>Why a file the project names is not in the copy.</summary>
public enum MissingInputReason
{
    /// <summary>That version does not have the file (never added, or ignored).</summary>
    NotInVersion,
    /// <summary>It is outside the repository, and not on this computer either.</summary>
    OutsideRepository,
    /// <summary>Only a Git LFS pointer is there; the contents were not downloaded.</summary>
    LfsPointer,
    /// <summary>It is in a submodule.</summary>
    Submodule,
    /// <summary>It is reached through a symbolic link that was not followed.</summary>
    SymbolicLink,
}

/// <param name="Path">The path as written.</param>
/// <param name="From">The file that names it, relative to the copy ('/'-separated).</param>
/// <param name="Required">Therion stops without it (a survey file or configuration, not a sketch or picture).</param>
/// <param name="OriginalPath">Where the original project would have it; null when it cannot be told.</param>
public sealed record MissingInput(string Path, string From, int Line, MissingInputReason Reason, bool Required, string? OriginalPath);

/// <summary>An output that would have been written outside the copy.</summary>
/// <param name="Requested">The path as written after <c>-o</c>.</param>
/// <param name="ActualPath">Where it is written instead (full path, in the copy).</param>
/// <param name="OriginalPath">The file the original project writes there; null when it cannot be told.</param>
public sealed record RedirectedOutput(string Requested, string ActualPath, string? OriginalPath, string From, int Line);

/// <summary>A command line the project would run: a <c>system</c> line, or a line of its therion.ini.</summary>
public sealed record ProjectCommand(string Text, string From, int Line);

public sealed record IsolationSource
{
    /// <summary>The folder with the copy (the whole repository, so files beside the project are found).</summary>
    public required string CopyRoot { get; init; }

    /// <summary>The configuration to compile, relative to <see cref="CopyRoot"/>.</summary>
    public required string Entry { get; init; }

    /// <summary>The folder the copy was made from; null when there is none to compare paths with.</summary>
    public string? OriginalRoot { get; init; }

    /// <summary>Files and folders of the version that the copy does not have, by relative path, with the reason.</summary>
    public IReadOnlyDictionary<string, MissingInputReason> Unavailable { get; init; } = new Dictionary<string, MissingInputReason>();
}

public sealed class IsolatedProject
{
    /// <summary>The folder in the copy that receives redirected outputs and copied fragments.</summary>
    private const string OwnFolder = "thide-build";
    private const int MaxFiles = 20000;

    // therion.ini lines that name no program: everything else in a project's own ini is asked about.
    private static readonly HashSet<string> HarmlessIni = new(StringComparer.Ordinal)
    {
        "cs-def", "cs-trans", "encoding-default", "encoding-sql", "language", "loop-closure", "proj-missing-grid",
        "source-path", "tex-refs-registers", "text", "units",
    };

    // Blocks whose lines are not commands to the file reader: an `input` in them is not followed.
    private static readonly Dictionary<string, string> ConfigBlocks = new(StringComparer.Ordinal)
    {
        ["layout"] = "endlayout", ["lookup"] = "endlookup", ["comment"] = "endcomment",
    };
    private static readonly Dictionary<string, string> DataBlocks = new(StringComparer.Ordinal)
    {
        ["layout"] = "endlayout", ["lookup"] = "endlookup", ["comment"] = "endcomment", ["centreline"] = "endcentreline",
        ["centerline"] = "endcenterline", ["surface"] = "endsurface", ["map"] = "endmap", ["grade"] = "endgrade",
        ["line"] = "endline", ["area"] = "endarea",
    };

    private readonly string _root;
    private readonly string? _original;
    private readonly IsolationSource _source;
    private readonly string _entryFolder;
    private readonly string _own;
    private readonly List<PlannedFile> _files = [];
    /// <summary>The files read or about to be, and whether as a configuration.</summary>
    private readonly Dictionary<string, bool> _seen = new(PathComparer);
    private readonly List<string> _searchFolders = [];
    private readonly Queue<(string Path, bool IsConfig)> _pending = new();
    private readonly List<string> _outputFolders = [];
    private readonly Dictionary<string, string> _copiedIn = new(PathComparer);
    private readonly List<RedirectedOutput> _redirected = [];
    private readonly List<ProjectCommand> _commands = [];
    private readonly List<MissingInput> _missing = [];
    private readonly List<string> _external = [];
    private bool _droppedTemporaryFolder;

    private static StringComparer PathComparer => OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
    private static StringComparison PathComparison => OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    private IsolatedProject(IsolationSource source)
    {
        _source = source;
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source.CopyRoot));
        _original = source.OriginalRoot is { } o ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(o)) : null;
        EntryPath = Path.GetFullPath(Path.Combine(_root, source.Entry.Replace('/', Path.DirectorySeparatorChar)));
        if (!IsUnder(_root, EntryPath)) throw new ArgumentException("The configuration is outside the copy.", nameof(source));
        _entryFolder = Path.GetDirectoryName(EntryPath)!;
        var own = Path.Combine(_root, OwnFolder);
        for (int n = 2; File.Exists(own) || Directory.Exists(own); n++) own = Path.Combine(_root, OwnFolder + "-" + n);
        _own = own;
    }

    /// <summary>The configuration to give Therion (full path, in the copy).</summary>
    public string EntryPath { get; }
    public IReadOnlyList<RedirectedOutput> Redirected => _redirected;
    /// <summary>What the project would run while it compiles. Nothing of it runs unless <see cref="Apply"/> is told so.</summary>
    public IReadOnlyList<ProjectCommand> Commands => _commands;
    public IReadOnlyList<MissingInput> Missing => _missing;
    /// <summary>Files outside the project that are read as they are today (full paths).</summary>
    public IReadOnlyList<string> External => _external;
    /// <summary>The project's therion.ini sets a temporary folder, which is not used.</summary>
    public bool TemporaryFolderIgnored => _droppedTemporaryFolder;

    /// <summary>Reads the project from its configuration on. Nothing is changed yet.</summary>
    public static IsolatedProject Read(IsolationSource source, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var project = new IsolatedProject(source);
        if (!File.Exists(project.EntryPath)) throw new FileNotFoundException("The configuration is not in the copy.", project.EntryPath);
        project.Walk(ct);
        return project;
    }

    /// <summary>Writes the changes into the copy and makes the folders its outputs go to.</summary>
    /// <param name="runCommands">Keep <see cref="Commands"/>; else their lines are left out.</param>
    public void Apply(bool runCommands)
    {
        foreach (var file in _files)
        {
            if (!file.IsChanged(runCommands)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(file.Path)!);
            File.WriteAllText(file.Path, file.Compose(runCommands), Encoding.Latin1);
        }
        foreach (var folder in _outputFolders)
        {
            try { Directory.CreateDirectory(folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a file is in the way: Therion says so */ }
        }
    }

    // ---- reading ------------------------------------------------------------------------------

    private sealed class PlannedFile(string path, bool isNew)
    {
        public string Path { get; } = path;
        public List<(TherionCommandLine Line, string? Replacement, bool IsCommand)> Lines { get; } = [];

        public bool IsChanged(bool runCommands) =>
            isNew || Lines.Any(l => l.Replacement is not null || l.Line.Ambiguous || (l.IsCommand && !runCommands));

        public string Compose(bool runCommands)
        {
            var text = new StringBuilder();
            foreach (var (line, replacement, isCommand) in Lines)
            {
                var written = isCommand && !runCommands ? "" : replacement ?? (line.Ambiguous ? line.Text : null);
                if (written is null) text.Append(line.Raw);
                else text.Append(written).Append('\n', line.LineCount);   // the line numbers after it stay
            }
            return text.ToString();
        }
    }

    private void Walk(CancellationToken ct)
    {
        ReadIni(IniPath);
        Enqueue(EntryPath, isConfig: true);
        while (_pending.Count > 0 && _files.Count < MaxFiles)
        {
            ct.ThrowIfCancellationRequested();
            var (path, isConfig) = _pending.Dequeue();
            if (_seen[path] != isConfig) continue;         // read as a configuration instead
            if (TryRead(path) is not { } text) continue;
            _files.RemoveAll(f => PathComparer.Equals(f.Path, path));
            var file = new PlannedFile(path, isNew: false);
            _files.Add(file);
            ReadFile(file, text, isConfig, Path.GetDirectoryName(path)!);
        }
        // A project of more files than that was not checked to its end: refuse rather than guess.
        if (_pending.Count > 0) throw new InvalidDataException("The project reads too many files to check.");
    }

    private string IniPath => Path.Combine(_entryFolder, "therion.ini");

    /// <summary>Reads <paramref name="path"/> once. A file used both as survey data and as a configuration is
    /// read as a configuration, which is where outputs and commands count.</summary>
    private void Enqueue(string path, bool isConfig)
    {
        // Therion reads its therion.ini on its own first: the same file cannot be made safe for both readings.
        if (PathComparer.Equals(path, IniPath)) throw new InvalidDataException("The project reads its therion.ini as a survey file or configuration.");
        if (_seen.TryGetValue(path, out var known) && (known || !isConfig)) return;
        _seen[path] = isConfig;
        _pending.Enqueue((path, isConfig));
    }

    private static string? TryRead(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path, Encoding.Latin1) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private void ReadIni(string path)
    {
        if (TryRead(path) is not { } text) return;
        var file = new PlannedFile(path, isNew: false);
        foreach (var line in TherionCommandLines.Read(text))
        {
            // The ini is split as arguments from the first word on, so a quoted command counts too.
            var words = TherionCommandLines.SplitArguments(line.Text.Replace(TherionCommandLines.Bom, ""));
            var command = words.Count > 0 ? words[0] : "";
            if (command == "tmp-path")
            {
                _droppedTemporaryFolder = true;
                file.Lines.Add((line, "", false));
                continue;
            }
            bool runs = command.Length > 0 && !HarmlessIni.Contains(command);
            if (runs) _commands.Add(new ProjectCommand(Shown(line.Text), Relative(path), line.Line));
            file.Lines.Add((line, null, runs));
        }
        _files.Add(file);
    }

    /// <param name="folder">The folder relative names in the file start from.</param>
    private void ReadFile(PlannedFile file, string text, bool isConfig, string folder)
    {
        string? block = null;          // the end keyword of a block whose lines are not commands
        bool inlineSource = false;     // between a bare `source` and `endsource`: survey data in a configuration
        foreach (var line in TherionCommandLines.Read(text))
        {
            var command = line.Command;
            var args = line.Arguments;
            string? replacement = null;
            bool runs = false;
            var at = new Site(Relative(file.Path), line.Line, folder);

            if (block is not null)
            {
                if (command == block || (command is "endcentreline" or "endcenterline" && block is "endcentreline" or "endcenterline")) block = null;
                else if (command == "map-image" && args.Count >= 4) replacement = Reference(line, 3, at, required: false);
                else if (command == "bitmap" && args.Count >= 1) replacement = Reference(line, 0, at, required: false);
            }
            else if (isConfig && !inlineSource)
            {
                if (ConfigBlocks.TryGetValue(command, out var end)) block = end;
                else switch (command)
                {
                    case "export":
                        replacement = Export(line, at);
                        break;
                    case "system":
                        runs = true;
                        _commands.Add(new ProjectCommand(Shown(string.Join(' ', args)), at.From, line.Line));
                        break;
                    case "source" when args.Count == 0:
                        inlineSource = true;
                        break;
                    case "source":
                        if (!_searchFolders.Contains(folder, PathComparer)) _searchFolders.Add(folder);
                        replacement = Follow(line, at, isConfig: false, [_entryFolder, folder]);
                        break;
                    case "input" when args.Count > 0:
                        replacement = Follow(line, at, isConfig: true, [folder]);
                        break;
                }
            }
            else
            {
                if (inlineSource && command == "endsource") inlineSource = false;
                else if (DataBlocks.TryGetValue(command, out var end)) block = end;
                else if (command == "input" && args.Count > 0)
                    replacement = Follow(line, at, isConfig: false, [folder, _entryFolder, .. _searchFolders]);
                else if (command == "import" && args.Count > 0) replacement = Reference(line, 0, at, required: true);
                else if (command == "scrap") replacement = Sketches(line, at);
            }
            file.Lines.Add((line, replacement, runs));
        }
    }

    private sealed record Site(string From, int Line, string Folder);

    // ---- outputs ------------------------------------------------------------------------------

    /// <summary>The export with every output that leaves the copy redirected; null when none does.</summary>
    private string? Export(TherionCommandLine line, Site at)
    {
        var args = line.Arguments.ToArray();
        bool changed = false;
        for (int i = 0; i + 1 < args.Length; i++)
        {
            // Every pair is looked at, so an "-o" that is itself some option's value hides nothing.
            if (line.Arguments[i] is not ("-o" or "-output")) continue;
            var requested = TherionCommandLines.ToPath(line.Arguments[i + 1]);
            if (Inside(at.Folder, requested) is { } kept)
            {
                if (Path.GetDirectoryName(kept) is { } parent) _outputFolders.Add(parent);
                continue;
            }
            var folder = Path.Combine(_own, "outputs", (_redirected.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            var actual = Path.Combine(folder, SafeName(requested));
            _outputFolders.Add(folder);
            _redirected.Add(new RedirectedOutput(requested, actual, OriginalOf(at.Folder, requested), at.From, line.Line));
            args[i + 1] = Argument(actual);
            changed = true;
        }
        return changed ? TherionCommandLines.Compose(line.Command, args) : null;
    }

    /// <summary>Where <paramref name="path"/>, written from <paramref name="folder"/>, ends up when that is inside
    /// the copy on every platform; null when it is absolute anywhere, or climbs out.</summary>
    private string? Inside(string folder, string path)
    {
        if (!IsUnder(_root, folder) && !SamePath(_root, folder)) return null;
        if (path.Length == 0 || path[0] is '/' or '\\') return null;
        if (path.Contains(':') && (OperatingSystem.IsWindows() || (path.Length > 1 && path[1] == ':'))) return null;
        int depth = Path.GetRelativePath(_root, folder) is var rel && rel == "." ? 0
            : rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length;
        foreach (var part in path.Split('/', '\\'))
        {
            if (part.Length == 0 || part == ".") continue;
            // ".." and what Windows may read as it ("... ", ".. ").
            if (part.Count(c => c == '.') > 1 && part.All(c => c is '.' or ' ')) { if (--depth < 0) return null; }
            else depth++;
        }
        var full = Path.GetFullPath(Path.Combine(folder, path));
        return IsUnder(_root, full) ? full : null;
    }

    private static string SafeName(string path)
    {
        var name = path.TrimEnd('/', '\\');
        name = name[(name.LastIndexOfAny(['/', '\\', ':']) + 1)..];
        name = new string(name.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray()).TrimStart('.');
        return name.Length == 0 ? "output" : name;
    }

    // ---- inputs -------------------------------------------------------------------------------

    /// <summary>A survey file or configuration fragment: read next, wherever it is.</summary>
    private string? Follow(TherionCommandLine line, Site at, bool isConfig, IReadOnlyList<string> folders)
    {
        var written = TherionCommandLines.ToPath(line.Arguments[0]);
        if (Locate(written, at.Folder, folders, withExtensions: !isConfig) is not { } found)
        {
            AddMissing(written, at, required: true);
            return KeepAway(line, 0, at, written);
        }
        if (IsUnder(_root, found.Path))
        {
            Enqueue(found.Path, isConfig);
            return found.Rewrite ? Replace(line, 0, found.Path) : null;
        }
        AddExternal(found.Path);
        if (!isConfig) return found.Rewrite ? Replace(line, 0, found.Path) : null;

        // A fragment out there may export and run commands: a copy of it is checked and read instead.
        if (!_copiedIn.TryGetValue(found.Path, out var copy))
        {
            if (TryRead(found.Path) is not { } text)
            {
                AddMissing(written, at, required: true);
                return KeepAway(line, 0, at, written);
            }
            copy = Path.Combine(_own, "config", (_copiedIn.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), SafeName(found.Path));
            _copiedIn[found.Path] = copy;
            var file = new PlannedFile(copy, isNew: true);
            _files.Add(file);
            ReadFile(file, text, isConfig: true, Path.GetDirectoryName(found.Path)!);
        }
        return Replace(line, 0, copy);
    }

    /// <summary>A file Therion reads that brings in no others (a model, a picture).</summary>
    private string? Reference(TherionCommandLine line, int index, Site at, bool required)
    {
        var written = TherionCommandLines.ToPath(line.Arguments[index]);
        if (written.Length == 0) return null;
        if (Locate(written, at.Folder, [at.Folder], withExtensions: false) is not { } found)
        {
            AddMissing(written, at, required);
            return KeepAway(line, index, at, written);
        }
        if (!IsUnder(_root, found.Path)) AddExternal(found.Path);
        return found.Rewrite ? Replace(line, index, found.Path) : null;
    }

    /// <summary>A missing file named by a full path (or one that climbs out), pointed at a place in the copy where nothing is. Left as
    /// written it leads to today's project, which may have the file: compiled anyway, a configuration there
    /// would export over today's maps and run its commands unasked. Null for a path that stays in the copy.</summary>
    private string? KeepAway(TherionCommandLine line, int index, Site at, string written) =>
        Path.IsPathRooted(written) || Inside(at.Folder, written) is null ? Replace(line, index, Path.Combine(_own, "missing", SafeName(written))) : null;

    private string? Sketches(TherionCommandLine line, Site at)
    {
        string? result = null;
        for (int i = 1; i + 1 < line.Arguments.Count; i++)
            if (line.Arguments[i] == "-sketch" && Reference(line, i + 1, at, required: false) is { } changed)
                line = new TherionCommandLine(line.Raw, result = changed, line.Line, line.LineCount, line.Ambiguous);   // there may be more of them
        return result;
    }

    /// <param name="Rewrite">The path as written would lead elsewhere (or nowhere) from the copy.</param>
    private sealed record Found(string Path, bool Rewrite);

    /// <summary>The file a path names: the copy's first, then (outside the project) today's.</summary>
    private Found? Locate(string written, string folder, IReadOnlyList<string> folders, bool withExtensions)
    {
        IEnumerable<string> Names(string full) => withExtensions ? [full, full + ".th", full + ".th2"] : [full];
        string? Existing(string? full) => full is null ? null : Names(full).FirstOrDefault(p => File.Exists(p) && Problem(p) is null);
        // A fragment copied in keeps reading from its own folder: every path in it has to be written out.
        bool moved = !IsUnder(_root, folder) && !SamePath(_root, folder);
        try
        {
            if (Path.IsPathRooted(written))
            {
                var full = Path.GetFullPath(written);
                if (_original is { } o && IsUnder(o, full))
                    return Existing(Path.Combine(_root, Path.GetRelativePath(o, full))) is { } own ? new Found(own, true) : null;
                return Existing(full) is { } there ? new Found(there, false) : null;
            }
            var bases = folders.Distinct(PathComparer).ToList();
            foreach (var b in bases)
            {
                var full = Path.GetFullPath(Path.Combine(b, written));
                if (_original is { } o && IsUnder(o, full)) full = Path.Combine(_root, Path.GetRelativePath(o, full));
                if (IsUnder(_root, full) && Existing(full) is { } own) return new Found(own, moved);
            }
            foreach (var b in bases)
                if (OriginalOf(b, written) is { } today && !(_original is { } o && IsUnder(o, today)) && Existing(today) is { } there)
                    return new Found(there, true);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { /* not a path */ }
        return null;
    }

    /// <summary>The place in the original project that <paramref name="written"/> names from <paramref name="folder"/> of the copy.</summary>
    private string? OriginalOf(string folder, string written)
    {
        try
        {
            if (Path.IsPathRooted(written)) return Path.GetFullPath(written);
            if (!IsUnder(_root, folder) && !SamePath(_root, folder)) return Path.GetFullPath(Path.Combine(folder, written));
            return _original is { } o ? Path.GetFullPath(Path.Combine(o, Path.GetRelativePath(_root, folder), written)) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    private void AddMissing(string written, Site at, bool required)
    {
        var original = OriginalOf(at.Folder, written);
        var reason = MissingInputReason.OutsideRepository;
        if (original is not null && _original is { } o && IsUnder(o, original))
            reason = Problem(Path.Combine(_root, Path.GetRelativePath(o, original)), withExtensions: true) ?? MissingInputReason.NotInVersion;
        else if (_original is null) reason = MissingInputReason.NotInVersion;
        var item = new MissingInput(written, at.From, at.Line, reason, required, original);
        if (!_missing.Contains(item)) _missing.Add(item);
    }

    /// <summary>Why the copy's <paramref name="full"/> is not the file it should be, from what the caller knows; null when nothing is wrong.</summary>
    private MissingInputReason? Problem(string full, bool withExtensions = false)
    {
        if (_source.Unavailable.Count == 0 || !IsUnder(_root, full)) return null;
        foreach (var name in withExtensions ? new[] { full, full + ".th", full + ".th2" } : [full])
            for (var rel = Relative(name); rel.Length > 0; rel = rel.LastIndexOf('/') is var cut and > 0 ? rel[..cut] : "")
                if (_source.Unavailable.TryGetValue(rel, out var reason)) return reason;
        return null;
    }

    private void AddExternal(string path)
    {
        if (!_external.Contains(path, PathComparer)) _external.Add(path);
    }

    // ---- paths --------------------------------------------------------------------------------

    private static string Replace(TherionCommandLine line, int index, string path)
    {
        var args = line.Arguments.ToArray();
        args[index] = Argument(path);
        return TherionCommandLines.Compose(line.Command, args);
    }

    /// <summary>The full path as an argument, with '/' (Therion looks for the folder of a file at the last '/').</summary>
    private static string Argument(string path) =>
        TherionCommandLines.FromPath(OperatingSystem.IsWindows() ? path.Replace('\\', '/') : path);

    private string Relative(string full) =>
        IsUnder(_root, full) ? Path.GetRelativePath(_root, full).Replace(Path.DirectorySeparatorChar, '/') : full;

    private static string Shown(string latin1) => TherionCommandLines.ToPath(latin1).Trim();

    private static bool SamePath(string a, string b) => string.Equals(a, b, PathComparison);

    private static bool IsUnder(string root, string path) =>
        path.Length > root.Length && path.StartsWith(root, PathComparison)
        && (path[root.Length] == Path.DirectorySeparatorChar || Path.EndsInDirectorySeparator(root));
}
