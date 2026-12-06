// Compile refuses to start Therion while a file the build reads holds merge conflict markers, and says
// which file. Invented project files only.

using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Reflection;
using Therion.Build;
using Therion.Processing.Abstractions;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels;
using ThIDE.ViewModels.Docking;

namespace ThIDE.Tests;

[Collection(UiLanguageCollection.Name)]
public sealed class BuildConflictRefusalTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("thide-conflict-build-").FullName;
    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch { } }

    private sealed class Compiler : ITherionCompiler
    {
        public readonly List<string> Built = [];
        public ValueTask<CompileResult> CompileAsync(string entryPointPath, IProgress<CompilerOutputLine>? progress = null, CancellationToken cancellationToken = default)
        {
            Built.Add(entryPointPath);
            return new(new CompileResult(0, ImmutableArray<Therion.Core.Diagnostic>.Empty, ImmutableArray<OutputArtifact>.Empty));
        }
    }

    private sealed class NoShell : IShellOpener
    {
        public bool Open(string path) => true;
        public bool RevealInFileManager(string path) => true;
    }

    private sealed class NoTools : IExternalToolLocator
    {
        public ValueTask<ToolInfo?> FindAsync(string toolId, CancellationToken cancellationToken = default) => new((ToolInfo?)null);
    }

    private (BuildViewModel Vm, Compiler Compiler) Make(string active, IReadOnlyList<string> loaded)
    {
        var session = WorkspaceEditServiceTests.Stub<IWorkspaceSession>.Create(m => m.Name switch
        {
            "get_ActiveThconfig" => new ThconfigCandidate(active, Path.GetFileName(active), false),
            "get_RootPath" => _root,
            "get_LoadedFiles" => loaded,
            "get_Candidates" => new List<ThconfigCandidate>(),
            "Covers" => true,
            _ => null,
        });
        var docs = new ObservableCollection<FileDocumentViewModel>();
        var documents = WorkspaceEditServiceTests.Stub<IDocumentService>.Create(m => m.Name switch
        {
            "get_Documents" => docs,
            "get_CurrentText" => string.Empty,
            "get_CurrentDiagnostics" => ImmutableArray<Therion.Core.Diagnostic>.Empty,
            _ => m.ReturnType == typeof(Task) ? Task.CompletedTask : null,
        });
        var compiler = new Compiler();
        var vm = new BuildViewModel(compiler, new CompileGate(), new NoShell(), new NoTools(), documents,
            new JsonOutputArtifactCache(Path.Combine(_root, "cache")), session);
        return (vm, compiler);
    }

    private string File_(string name, string text)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public async Task A_file_with_markers_stops_the_build_and_is_named()
    {
        var config = File_("thconfig", "source index.th\n");
        var index = File_("index.th", "survey cave\n  input north.th\nendsurvey\n");
        var north = File_("north.th", "survey north\n<<<<<<< HEAD\n  # mine\n=======\n  # theirs\n>>>>>>> origin/main\nendsurvey\n");
        var (vm, compiler) = Make(config, [config, index, north]);

        var outcome = await vm.RunBuildAsync(config);

        Assert.Null(outcome);
        Assert.Empty(compiler.Built);
        Assert.Equal(string.Format(Tr.Get("Build_ConflictMarkersFmt"), "north.th:2"), vm.Status);
    }

    [Fact]
    public async Task Once_resolved_the_build_runs()
    {
        var config = File_("thconfig", "source index.th\n");
        var index = File_("index.th", "survey cave\n  # ======= a heading, indented, is no marker\nendsurvey\n");
        var (vm, compiler) = Make(config, [config, index]);

        await vm.RunBuildAsync(config);

        Assert.Equal([config], compiler.Built);
    }

    [Fact]
    public void Another_thconfig_is_checked_on_its_own()
    {
        var active = File_("a.thconfig", "source index.th\n");
        var other = File_("b.thconfig", "<<<<<<< HEAD\nsource x.th\n=======\nsource y.th\n>>>>>>> z\n");
        var index = File_("index.th", "survey a\n=======\nendsurvey\n");
        var (vm, _) = Make(active, [active, index]);

        var forOther = vm.UnresolvedConflicts(other);
        Assert.Equal([other], forOther.Select(c => c.Path));   // the active project's files are not its files
        var forActive = vm.UnresolvedConflicts(active);
        Assert.Equal([index], forActive.Select(c => c.Path));
    }
}
