// Every operation the Git log groups commands under has a name in English and Romanian, and every
// operation ThIDE starts (RunCoreAsync, BeginOperation) is named with one of GitOperationNames, so no
// row shows an identifier or a dash. A run outside any operation is named by git's command.

using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Therion.Vcs;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

[Collection(UiLanguageCollection.Name)]
public sealed class GitOperationNamesTests
{
    private static DirectoryInfo Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ThIDE.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!;
    }

    private static Dictionary<string, string> Read(string file) =>
        XDocument.Load(Path.Combine(Root().FullName, "ThIDE", "Resources", file)).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

    public static TheoryData<string> Names()
    {
        var data = new TheoryData<string>();
        foreach (var f in typeof(GitOperationNames).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral))
            data.Add((string)f.GetRawConstantValue()!);
        return data;
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Every_operation_has_a_name_in_both_languages(string operation)
    {
        foreach (var file in new[] { "Strings.resx", "Strings.ro.resx" })
        {
            Assert.True(Read(file).TryGetValue("GitLog_Op_" + operation, out var name), $"GitLog_Op_{operation} is missing in {file}");
            Assert.False(string.IsNullOrWhiteSpace(name));
        }
    }

    [Fact]
    public void Every_operation_ThIDE_starts_is_named_with_a_known_name()
    {
        var call = new Regex(@"\b(?:RunCoreAsync|GitCommandLog\.BeginOperation)\(\s*(?!string operation)(?<arg>[^,)]*)", RegexOptions.CultureInvariant);
        var bad = new List<string>();
        var found = 0;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Root().FullName, "ThIDE"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
            var text = File.ReadAllText(file);
            var gitSync = Path.GetFileName(file).StartsWith("GitSyncService", StringComparison.Ordinal);
            foreach (Match m in call.Matches(text))
            {
                // RunCoreAsync is GitSyncService's; other classes have their own methods of that name.
                if (m.Value.StartsWith("RunCoreAsync", StringComparison.Ordinal) && !gitSync) continue;
                found++;
                var arg = m.Groups["arg"].Value.Trim();
                if (gitSync && arg == "operation") continue;   // RunCoreAsync passing its own argument on
                // A name, or a choice between names, or the engine step's name.
                var ok = arg.StartsWith("GitOperationNames.", StringComparison.Ordinal)
                         || arg.StartsWith("OperationName(", StringComparison.Ordinal)
                         || Regex.IsMatch(arg, @"\?\s*GitOperationNames\.\w+\s*:\s*GitOperationNames\.\w+$");
                if (!ok) bad.Add(Path.GetFileName(file) + ": " + m.Value);
            }
        }
        Assert.True(found > 20, "the scan found the calls");
        Assert.True(bad.Count == 0, "Not named with GitOperationNames: " + string.Join("; ", bad));
    }

    [Fact]
    public void A_run_outside_any_operation_is_named_by_git_s_command()
    {
        var log = new GitCommandLog();
        var vm = new GitLogViewModel(log, a => a());
        log.Add(DateTimeOffset.Now, "/work/cave", ["-c", "core.quotepath=false", "config", "--get", "user.name"],
            new GitResult(0, Encoding.UTF8.GetBytes("Ana\n"), ""), TimeSpan.FromMilliseconds(3), background: false);

        var row = Assert.Single(vm.Entries);
        Assert.Equal(string.Format(ThIDE.Resources.Tr.Get("GitLog_OtherFmt"), "config"), row.Operation);
        Assert.DoesNotContain("-", row.Operation.Replace("git config", ""));
        Assert.Contains("  git config  exit 0", GitCommandLog.Format(log.Snapshot()));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Named_operations_show_their_name_in_the_interface_language(string operation) =>
        Assert.Equal(ThIDE.Resources.Tr.Get("GitLog_Op_" + operation), GitLogEntry.DisplayName(operation));
}
