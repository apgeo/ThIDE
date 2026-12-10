// Probe for the Mapiah compatibility check (tools/mapiah-compat/README.md).
//
//   scaffolds <dir>                 writes the .th2 files ThIDE creates for a new scrap into <dir>
//   compare <inputs> <rewrites> <json>
//                                   reads every .th2 under <inputs> and its Mapiah rewrite (same relative
//                                   path under <rewrites>) with ThIDE's own reader and parser, and writes
//                                   per-file element counts and the warning/error codes the rewrite has
//                                   and the original does not. Counts and codes only, never file contents.

using System.Text.Json;
using Therion.Core;
using Therion.Syntax;
using Therion.Workspace.Editing;
using Therion.Workspace.Import;

return args switch
{
    ["scaffolds", var dir] => Scaffolds(dir),
    ["compare", var inputs, var rewrites, var json] => Compare(inputs, rewrites, json),
    _ => Usage(),
};

static int Usage()
{
    Console.Error.WriteLine("usage: Th2Probe scaffolds <dir> | compare <inputs> <rewrites> <out.json>");
    return 2;
}

static int Scaffolds(string dir)
{
    Directory.CreateDirectory(dir);
    File.WriteAllText(Path.Combine(dir, "scaffold_plain.th2"), Th2Scaffold.NewScrap("s1"));
    File.WriteAllText(Path.Combine(dir, "scaffold_sketch.th2"), Th2Scaffold.NewScrap("s2", "extended", "sk/a b.xvi"));
    return 0;
}

static int Compare(string inputs, string rewrites, string jsonPath)
{
    var files = new SortedDictionary<string, object?>(StringComparer.Ordinal);
    foreach (var original in Directory.EnumerateFiles(inputs, "*.th2", SearchOption.AllDirectories))
    {
        var rel = Path.GetRelativePath(inputs, original).Replace('\\', '/');
        var rewrite = Path.Combine(rewrites, rel);
        var before = Summarize(original);
        if (!File.Exists(rewrite))
        {
            files[rel] = new { original = before.Counts, rewrite = (Counts?)null, newCodes = Array.Empty<string>() };
            continue;
        }
        var after = Summarize(rewrite);
        // Each warning/error of the rewrite whose code the original does not have at all.
        var newCodes = after.Codes.Where(c => !before.Codes.Contains(c)).OrderBy(c => c, StringComparer.Ordinal).ToArray();
        files[rel] = new { original = before.Counts, rewrite = after.Counts, newCodes };
    }
    File.WriteAllText(jsonPath, JsonSerializer.Serialize(new { files }, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"compared {files.Count} files");
    return 0;
}

static (Counts Counts, List<string> Codes) Summarize(string path)
{
    // Read as ThIDE reads a file (encoding line, BOM), then parse with its .th2 parser.
    var text = SourceFileIo.Read(path).Text;
    var result = new Th2Parser().Parse(path, text);
    int scraps = 0, points = 0, lines = 0, areas = 0, vertices = 0;
    void Walk(IEnumerable<TherionNode> nodes)
    {
        foreach (var n in nodes)
            switch (n)
            {
                case ScrapBlock s: scraps++; Walk(s.Children); break;
                case PointObject: points++; break;
                case LineObject l: lines++; vertices += l.Vertices.Length; break;
                case AreaObject: areas++; break;
                case BlockCommand b: Walk(b.Children); break;
            }
    }
    Walk(result.Value?.Children ?? default);
    var codes = result.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning).Select(d => d.Code.ToString()).ToList();
    return (new Counts(scraps, points, lines, areas, vertices), codes);
}

record Counts(int scraps, int points, int lines, int areas, int vertices);
