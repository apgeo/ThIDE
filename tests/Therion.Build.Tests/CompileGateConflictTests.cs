// A build refuses to start while a file it reads holds merge conflict markers. Invented files only.

using System.Text;
using Therion.Build;

namespace Therion.Build.Tests;

public sealed class CompileGateConflictTests
{
    private static readonly Dictionary<string, byte[]> Files = new()
    {
        ["/p/thconfig"] = Encoding.UTF8.GetBytes("source index.th\nexport map -o plan.pdf\n"),
        ["/p/index.th"] = Encoding.UTF8.GetBytes("survey cave\n  input north.th\nendsurvey\n"),
        ["/p/north.th"] = Encoding.Latin1.GetBytes("survey north -title \"Peştera Mică\"\n<<<<<<< HEAD\n  1 2 5.5 90 0\n=======\n  1 2 7.0 90 0\n>>>>>>> origin/main\nendsurvey\n"),
    };

    private static byte[]? Read(string path) => Files.TryGetValue(path, out var b) ? b : null;

    [Fact]
    public void Files_with_markers_are_named_with_the_first_marker_line()
    {
        var found = CompileGate.FindUnresolvedConflicts(["/p/thconfig", "/p/index.th", "/p/north.th", "/p/north.th", "/p/missing.th"], Read);

        var f = Assert.Single(found);
        Assert.Equal("/p/north.th", f.Path);
        Assert.Equal(2, f.Line);
        Assert.Equal("Not compiled: unresolved merge conflict markers in north.th (line 2). Resolve the conflicts first.",
            CompileGate.RefusalMessage(found));
    }

    [Fact]
    public void A_clean_project_is_not_refused() =>
        Assert.Empty(CompileGate.FindUnresolvedConflicts(["/p/thconfig", "/p/index.th"], Read));

    [Fact]
    public void Files_are_read_from_disk_by_default()
    {
        var dir = Path.Combine(Path.GetTempPath(), "thide-gate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "a.th");
            File.WriteAllText(file, "survey a\n=======\nendsurvey\n");
            Assert.Equal(2, Assert.Single(CompileGate.FindUnresolvedConflicts([file])).Line);
        }
        finally { Directory.Delete(dir, true); }
    }
}
