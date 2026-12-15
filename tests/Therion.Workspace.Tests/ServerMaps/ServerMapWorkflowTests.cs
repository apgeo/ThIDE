// "Compile the maps on the server": the workflow file per host (read back with a strict YAML reader),
// the thconfigs and outputs it is made from, quoting of awkward names, and the files on disk (written,
// replaced, refused when someone else's file is in the way, removed). Invented projects only.

using Therion.Workspace.ServerMaps;

namespace Therion.Workspace.Tests.ServerMaps;

public sealed class ServerMapWorkflowTests : IDisposable
{
    private readonly string _top = Path.Combine(Path.GetTempPath(), "thide-servermaps-" + Guid.NewGuid().ToString("N"));

    public ServerMapWorkflowTests() => Directory.CreateDirectory(_top);

    public void Dispose()
    {
        try { Directory.Delete(_top, true); } catch { /* best effort */ }
    }

    private const string Thconfig = "source index.th\nexport map -output out/cave-plan.pdf\nexport model -fmt loch -output cave.lox\n";

    private string Put(string rel, string text)
    {
        var full = Path.Combine(_top, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    private IReadOnlyList<ServerMapTarget> Targets(params (string Rel, string Text)[] thconfigs) =>
        ServerMapWorkflow.Targets(_top, thconfigs.Select(t => (Path.Combine(_top, t.Rel.Replace('/', Path.DirectorySeparatorChar)), t.Text)));

    private static Dictionary<string, object?> Map(object? o) => Assert.IsType<Dictionary<string, object?>>(o);
    private static List<object?> List(object? o) => Assert.IsType<List<object?>>(o);

    // ---- what the file is made from ---------------------------------------------------------------

    [Fact]
    public void Each_thconfig_in_the_repository_brings_its_folder_its_outputs_and_its_log()
    {
        var targets = Targets(("cave/thconfig", Thconfig), ("cave/extra.thconfig", "export map\n"), ("../elsewhere/thconfig", Thconfig));

        Assert.Equal(["cave/extra.thconfig", "cave/thconfig"], targets.Select(t => t.Thconfig));
        var main = targets[1];
        Assert.Equal("cave", main.Folder);
        Assert.Equal("thconfig", main.FileName);
        Assert.Equal(["cave/out/cave-plan.pdf", "cave/cave.lox", "cave/therion.log"], main.Outputs);
        // An export without -output: the usual result files in its folder.
        Assert.Equal(["cave/*.pdf", "cave/*.lox", "cave/*.3d", "cave/therion.log"], targets[0].Outputs);

        var top = Targets(("thconfig", "export map -output ../outside.pdf\n"));
        Assert.Equal(".", Assert.Single(top).Folder);
        Assert.Equal(["therion.log"], top[0].Outputs);
    }

    // ---- one file per host ----------------------------------------------------------------------------

    public static TheoryData<CiHost, string> Paths => new()
    {
        { CiHost.Forgejo, ".forgejo/workflows/thide-maps.yml" },
        { CiHost.Gitea, ".gitea/workflows/thide-maps.yml" },
        { CiHost.GitHub, ".github/workflows/thide-maps.yml" },
        { CiHost.GitLab, ".gitlab-ci.yml" },
    };

    [Theory]
    [MemberData(nameof(Paths))]
    public void Every_host_gets_its_file_where_it_reads_it_marked_as_ThIDEs(CiHost host, string path)
    {
        foreach (var install in new[] { TherionInstall.Package, TherionInstall.Container })
        {
            var options = new ServerMapOptions(host, install, install == TherionInstall.Container ? "registry.example.invalid/caving/therion:6.4" : null);
            var file = ServerMapWorkflow.Generate(options, Targets(("cave/thconfig", Thconfig)));
            Assert.Equal(path, file.Path);
            Assert.True(ServerMapWorkflow.IsOurs(file.Content));
            Assert.Equal(options, ServerMapWorkflow.ReadSettings(file.Content));
            Assert.NotNull(MiniYaml.Parse(file.Content));
            Assert.Equal(install == TherionInstall.Package, file.Content.Contains("apt-get install -y --no-install-recommends therion", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(CiHost.Forgejo, "docker", "node:20-bookworm", "v3")]
    [InlineData(CiHost.Gitea, "ubuntu-latest", "node:20-bookworm", "v3")]
    [InlineData(CiHost.GitHub, "ubuntu-latest", null, "v4")]
    public void An_Actions_workflow_installs_Therion_compiles_each_thconfig_and_keeps_the_results(CiHost host, string runsOn, string? image, string artifactVersion)
    {
        var file = ServerMapWorkflow.Generate(new ServerMapOptions(host, TherionInstall.Package),
            Targets(("cave/thconfig", Thconfig), ("thconfig", "export map -output overview.pdf\n")));
        var doc = Map(MiniYaml.Parse(file.Content));

        Assert.Equal("Therion maps", doc["name"]);
        var on = Map(doc["on"]);
        Assert.True(on.ContainsKey("push"));
        Assert.True(on.ContainsKey("workflow_dispatch"));
        var job = Map(Map(doc["jobs"])["maps"]);
        Assert.Equal(runsOn, job["runs-on"]);
        if (image is null) Assert.False(job.ContainsKey("container"));
        else Assert.Equal(image, Map(job["container"])["image"]);

        var steps = List(job["steps"]).Select(Map).ToList();
        Assert.Equal("actions/checkout@v4", steps[0]["uses"]);
        var install = (string)steps[1]["run"]!;
        Assert.Contains("apt-get update\n", install);
        Assert.Equal(host == CiHost.GitHub, install.Contains("sudo ", StringComparison.Ordinal));

        var compile = steps.Where(s => s.TryGetValue("name", out var n) && ((string)n!).StartsWith("Compile ", StringComparison.Ordinal)).ToList();
        Assert.Equal(["cave", "."], compile.Select(s => s["working-directory"]));
        Assert.Equal(["therion 'thconfig'\n", "therion 'thconfig'\n"], compile.Select(s => s["run"]));

        var keep = steps[^1];
        Assert.Equal("always()", keep["if"]);
        Assert.Equal("actions/upload-artifact@" + artifactVersion, keep["uses"]);
        var with = Map(keep["with"]);
        Assert.Equal("maps", with["name"]);
        Assert.Equal("cave/out/cave-plan.pdf\ncave/cave.lox\ncave/therion.log\noverview.pdf\ntherion.log\n", with["path"]);
    }

    [Fact]
    public void A_GitLab_job_installs_Therion_compiles_in_each_folder_and_keeps_the_results()
    {
        var file = ServerMapWorkflow.Generate(new ServerMapOptions(CiHost.GitLab, TherionInstall.Package), Targets(("cave/thconfig", Thconfig)));
        var job = Map(Map(MiniYaml.Parse(file.Content))["maps"]);

        Assert.Equal("debian:bookworm-slim", job["image"]);
        Assert.Equal(["apt-get update", "env DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends therion"], List(job["before_script"]));
        Assert.Equal(["(cd 'cave' && therion 'thconfig')\n"], List(job["script"]));
        var artifacts = Map(job["artifacts"]);
        Assert.Equal("always", artifacts["when"]);
        Assert.Equal(["cave/out/cave-plan.pdf", "cave/cave.lox", "cave/therion.log"], List(artifacts["paths"]));
    }

    [Fact]
    public void A_container_image_replaces_the_install_step()
    {
        var github = Map(MiniYaml.Parse(ServerMapWorkflow.Generate(
            new ServerMapOptions(CiHost.GitHub, TherionInstall.Container, "registry.example.invalid/therion:6.4"), Targets(("thconfig", Thconfig))).Content));
        var job = Map(Map(github["jobs"])["maps"]);
        Assert.Equal("registry.example.invalid/therion:6.4", Map(job["container"])["image"]);
        Assert.DoesNotContain(List(job["steps"]).Select(Map), s => s.TryGetValue("name", out var n) && (string?)n == "Install Therion");

        var gitlab = Map(Map(MiniYaml.Parse(ServerMapWorkflow.Generate(
            new ServerMapOptions(CiHost.GitLab, TherionInstall.Container, "registry.example.invalid/therion:6.4"), Targets(("thconfig", Thconfig))).Content))["maps"]);
        Assert.Equal("registry.example.invalid/therion:6.4", gitlab["image"]);
        Assert.False(gitlab.ContainsKey("before_script"));
    }

    [Fact]
    public void Awkward_names_are_quoted_for_YAML_and_for_the_shell()
    {
        var targets = Targets(("Peștera O'Brien: north #2/thconfig", "export map -output \"plan O'Brien.pdf\"\n"));
        var actions = Map(MiniYaml.Parse(ServerMapWorkflow.Generate(new ServerMapOptions(CiHost.Forgejo, TherionInstall.Package), targets).Content));
        var compile = List(Map(Map(actions["jobs"])["maps"])["steps"]).Select(Map).Single(s => s.ContainsKey("working-directory"));
        Assert.Equal("Peștera O'Brien: north #2", compile["working-directory"]);
        Assert.Equal("Compile Peștera O'Brien: north #2/thconfig", compile["name"]);

        var gitlab = Map(Map(MiniYaml.Parse(ServerMapWorkflow.Generate(new ServerMapOptions(CiHost.GitLab, TherionInstall.Package), targets).Content))["maps"]);
        Assert.Equal(["(cd 'Peștera O'\\''Brien: north #2' && therion 'thconfig')\n"], List(gitlab["script"]));
        Assert.Contains("Peștera O'Brien: north #2/plan O'Brien.pdf", List(Map(gitlab["artifacts"])["paths"]));
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("  ", "empty")]
    [InlineData("my image", "invalid")]
    [InlineData("-x", "invalid")]
    [InlineData("img'; rm", "invalid")]
    [InlineData("registry.example.invalid/therion:6.4", null)]
    public void A_container_image_must_be_one_word(string image, string? problem)
    {
        Assert.Equal(problem, ServerMapWorkflow.ImageProblem(image));
        if (problem is not null)
            Assert.Throws<ArgumentException>(() => ServerMapWorkflow.Generate(new ServerMapOptions(CiHost.GitHub, TherionInstall.Container, image), Targets(("thconfig", Thconfig))));
    }

    [Fact]
    public void Without_a_thconfig_there_is_nothing_to_compile()
    {
        Assert.Throws<ArgumentException>(() => ServerMapWorkflow.Generate(new ServerMapOptions(CiHost.GitHub, TherionInstall.Package), []));
    }

    [Fact]
    public void The_strict_reader_refuses_what_the_workflows_must_not_contain()
    {
        Assert.Throws<FormatException>(() => MiniYaml.Parse("a: 1\na: 2\n"));
        Assert.Throws<FormatException>(() => MiniYaml.Parse("a: b: c\n"));
        Assert.Throws<FormatException>(() => MiniYaml.Parse("a:\n\tb: 1\n"));
        Assert.Throws<FormatException>(() => MiniYaml.Parse("a: 'it's'\n"));
        Assert.Throws<FormatException>(() => MiniYaml.Parse("a: [1, 2]\n"));
        Assert.Throws<FormatException>(() => MiniYaml.Parse("a:\n  b: 1\n   c: 2\n"));
    }

    // ---- the files on disk ---------------------------------------------------------------------------------

    private GeneratedFile Make(CiHost host) => ServerMapWorkflow.Generate(new ServerMapOptions(host, TherionInstall.Package), Targets(("thconfig", Thconfig)));

    [Fact]
    public void Turning_it_on_writes_one_file_and_switching_host_replaces_ThIDEs_own()
    {
        Assert.Null(ServerMapFiles.Current(_top));

        var plan = ServerMapFiles.Plan(_top, Make(CiHost.Forgejo));
        Assert.True(plan.IsNew && plan.CanWrite);
        Assert.Empty(plan.Remove);
        ServerMapFiles.Apply(_top, plan);
        Assert.Equal(CiHost.Forgejo, ServerMapFiles.Current(_top)!.Host);
        Assert.DoesNotContain("\r", File.ReadAllText(Path.Combine(_top, ".forgejo", "workflows", "thide-maps.yml")));

        var again = ServerMapFiles.Plan(_top, Make(CiHost.Forgejo));
        Assert.False(again.IsNew);

        var github = ServerMapFiles.Plan(_top, Make(CiHost.GitHub));
        Assert.Equal([".forgejo/workflows/thide-maps.yml"], github.Remove);
        ServerMapFiles.Apply(_top, github);
        Assert.Equal(CiHost.GitHub, ServerMapFiles.Current(_top)!.Host);
        Assert.False(Directory.Exists(Path.Combine(_top, ".forgejo")));
    }

    [Fact]
    public void A_file_ThIDE_did_not_write_is_never_overwritten_or_removed()
    {
        Put(".gitlab-ci.yml", "test:\n  script:\n    - make check\n");
        Put(".github/workflows/thide-maps.yml", "name: mine\n");
        Put(".forgejo/workflows/other.yml", "name: other\n");

        var plan = ServerMapFiles.Plan(_top, Make(CiHost.GitLab));
        Assert.False(plan.CanWrite);
        Assert.Equal(".gitlab-ci.yml", plan.BlockedBy);
        Assert.Throws<InvalidOperationException>(() => ServerMapFiles.Apply(_top, plan));
        Assert.Null(ServerMapFiles.Current(_top));

        ServerMapFiles.Apply(_top, ServerMapFiles.Plan(_top, Make(CiHost.Forgejo)));
        Assert.Equal([".forgejo/workflows/thide-maps.yml"], ServerMapFiles.Remove(_top));
        Assert.Equal("test:\n  script:\n    - make check\n", File.ReadAllText(Path.Combine(_top, ".gitlab-ci.yml")));
        Assert.Equal("name: mine\n", File.ReadAllText(Path.Combine(_top, ".github", "workflows", "thide-maps.yml")));
        Assert.True(File.Exists(Path.Combine(_top, ".forgejo", "workflows", "other.yml")));
        Assert.Null(ServerMapFiles.Current(_top));
    }

    [Fact]
    public void Turning_it_off_removes_the_files_and_the_folders_left_empty()
    {
        ServerMapFiles.Apply(_top, ServerMapFiles.Plan(_top, Make(CiHost.Gitea)));
        Assert.Equal([".gitea/workflows/thide-maps.yml"], ServerMapFiles.Remove(_top));
        Assert.False(Directory.Exists(Path.Combine(_top, ".gitea")));
        Assert.True(Directory.Exists(_top));
        Assert.Empty(ServerMapFiles.Remove(_top));
    }
}
