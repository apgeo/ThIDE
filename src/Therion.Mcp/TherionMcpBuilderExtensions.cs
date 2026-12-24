using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Therion.Mcp.Mutations;
using Therion.Mcp.Prompts;
using Therion.Mcp.Resources;
using Therion.Mcp.Tools;

namespace Therion.Mcp;

/// <summary>How much of the catalog a host is allowed to see.</summary>
public enum McpProfile
{
    /// <summary>Read-only. Nothing in this profile can change a file, a sidecar, or run a program.</summary>
    Data,

    /// <summary>Everything: reads, mutations, exports, and the compiler. The default.</summary>
    Full,
}

/// <summary>
/// The single registration entry point both hosts share, so the tool catalog cannot drift between
/// the headless stdio server and the in-app HTTP server.
/// </summary>
public static class TherionMcpBuilderExtensions
{
    /// <summary>
    /// Ring R1. Every tool here is annotated <c>readOnlyHint</c>, and the <c>data</c> profile is
    /// exactly this list — so the profile boundary and the annotations cannot disagree.
    /// </summary>
    private static readonly Type[] ReadOnlyToolTypes =
    [
        typeof(ServerInfoTool),
        typeof(WorkspaceTools),
        typeof(DiagnosticsTools),
        typeof(SymbolTools),
        typeof(GraphTools),
        typeof(AggregatorTools),
        typeof(StructuralTools),
        typeof(CalculatorTools),
        typeof(ProjectMetadataTools),
        typeof(ThbookTools),
        typeof(SyntaxTools),
        typeof(MeshSurveyReadTools),
        typeof(VcsTools),
    ];

    /// <summary>Ring R2 — writes files, writes sidecars, or runs the compiler.</summary>
    private static readonly Type[] MutatingToolTypes =
    [
        typeof(RenameTools),
        typeof(FormatTools),
        typeof(EditTools),
        typeof(MapTools),
        typeof(ScaffoldTools),
        typeof(ImportTools),
        typeof(MeshSurveyTools),
        typeof(ExportTools),
        typeof(ProjectStateTools),
        typeof(BuildTools),
    ];

    /// <summary>Ring R3 — registered only when the caller supplied a real <see cref="IUiBridge"/>.</summary>
    private static readonly Type[] UiToolTypes =
    [
        typeof(UiTools),
        typeof(ActionTools),
        typeof(CommandTools),
    ];

    /// <summary>
    /// Blender rendering — registered only when the caller supplied an <see cref="IBlenderRenderHost"/>.
    /// The read-only half goes with ring R1 (both profiles), the half that runs Blender with R2.
    /// </summary>
    private static readonly Type[] BlenderReadToolTypes = [typeof(BlenderStatusTools), typeof(BlenderTourTools)];
    private static readonly Type[] BlenderRenderToolTypes = [typeof(BlenderRenderTools), typeof(BlenderTourWriteTools)];

    /// <summary>Read-only MCP resources — a URI-addressable view of the R1 reads, in both profiles (T-04.1).</summary>
    private static readonly Type[] ResourceTypes =
    [
        typeof(WorkspaceResources),
    ];

    /// <summary>MCP prompts — ready-made task templates, in both profiles (T-04.3).</summary>
    private static readonly Type[] PromptTypes =
    [
        typeof(TherionPrompts),
    ];

    /// <summary>
    /// Registers the Therion tool catalog on an MCP server builder. Call <em>after</em> registering
    /// an <see cref="IUiBridge"/> if the host has a UI: the presence of one at this point is what
    /// selects the R3 catalog. Hosts without a UI get <see cref="NullUiBridge"/> and no R3 tools.
    /// Likewise an <see cref="IBlenderRenderHost"/> registered beforehand adds the Blender render tools.
    /// A host that wants the server to open a workspace at startup registers its own
    /// <see cref="WorkspaceHost"/> beforehand; otherwise an empty one is created and the model must
    /// call <c>load_workspace</c>.
    /// </summary>
    /// <param name="profile">
    /// <see cref="McpProfile.Data"/> registers only the read-only tools. A model cannot be talked into
    /// using a tool that was never registered, which is a stronger guarantee than a confirmation prompt.
    /// </param>
    public static IMcpServerBuilder AddTherionMcpTools(
        this IMcpServerBuilder builder, McpProfile profile = McpProfile.Full)
    {
        ArgumentNullException.ThrowIfNull(builder);

        bool hasUi = builder.Services.Any(d => d.ServiceType == typeof(IUiBridge));
        bool hasBlender = builder.Services.Any(d => d.ServiceType == typeof(IBlenderRenderHost));
        AddToolServices(builder.Services);

        // The named argument is load-bearing: a bare WithTools(someTypeArray) binds to the generic
        // WithTools<TToolType>(target) overload with TToolType = Type[], which registers nothing and
        // fails only later, as a missing tools/list capability.
        builder.WithTools(toolTypes: ToolTypes(profile, hasUi, hasBlender).ToArray());

        // Resources mirror the read-only tools, so they ship in both profiles. WorkspaceResources delegates
        // to DiagnosticsTools/GraphTools, so those must be resolvable services: the SDK builds tool types by
        // DI but doesn't register them as services, hence the explicit TryAddSingleton. Cast to
        // IEnumerable<Type> so the call binds to WithResources(IEnumerable<Type>), not the generic overload
        // (the same load-bearing detail as WithTools' named argument above).
        builder.WithResources((IEnumerable<Type>)ResourceTypes);

        // Prompts are guidance text, safe in both profiles: each leads with read tools, so the data
        // profile still gets useful analysis and the write steps degrade to advice.
        builder.WithPrompts((IEnumerable<Type>)PromptTypes);

        return builder;
    }

    /// <summary>The tool classes for a profile, in registration order (also used by the in-process dispatcher).</summary>
    internal static IReadOnlyList<Type> ToolTypes(McpProfile profile, bool includeUi, bool includeBlender = false)
    {
        var types = new List<Type>(ReadOnlyToolTypes);
        if (includeBlender) types.AddRange(BlenderReadToolTypes);
        if (profile is McpProfile.Full)
        {
            types.AddRange(MutatingToolTypes);
            if (includeBlender) types.AddRange(BlenderRenderToolTypes);
            if (includeUi) types.AddRange(UiToolTypes);
        }
        return types;
    }

    /// <summary>The services the tools resolve, with defaults a host's own registrations override.</summary>
    internal static void AddToolServices(IServiceCollection services)
    {
        services.TryAddSingleton<IUiBridge>(NullUiBridge.Instance);
        // The in-app host registers one that asks about the folder's trust, and a headless server started
        // with --allow-system-commands one that allows them; anyone else refuses a build that runs them.
        services.TryAddSingleton<IBuildApproval>(RefuseSystemCommandsBuildApproval.Instance);
        // Git runs only where it is allowed: the in-app host registers the user's "Allow git here" answer, the
        // headless programs that answer as ThIDE stored it, or --allow-git; anyone else gets no git at all.
        services.TryAddSingleton<IGitAccess>(RefuseGitAccess.Instance);
        // The in-app host registers a live IWorkspaceHost (backed by the running session) beforehand; a
        // headless host gets the disk-backed default here. Either way tools depend only on the interface.
        services.TryAddSingleton<IWorkspaceHost>(_ => new WorkspaceHost());
        services.TryAddSingleton<MutationEngine>();

        // The same per-root sidecars the IDE reads: a lead the model marks pushed is one the caver
        // sees marked pushed (D-027). A host with its own instances registers them first.
        services.TryAddSingleton<Workspace.IProjectMetadataStore>(_ => new Workspace.ProjectMetadataStore());
        services.TryAddSingleton<Workspace.ILeadStatusStore>(_ => new Workspace.LeadStatusStore());

        // The real compiler, found on PATH or in the usual places. A test — or the in-app host, which
        // has the user's configured override — registers its own first.
        services.TryAddSingleton<Processing.Abstractions.IExternalToolLocator>(_ => new Build.ExternalToolLocator());
        services.TryAddSingleton<Processing.Abstractions.ITherionCompiler>(sp =>
            new Build.TherionCompiler(sp.GetRequiredService<Processing.Abstractions.IExternalToolLocator>()));
        // One compile at a time. The in-app host registers the IDE's gate first, so run_build and the
        // Build pane share it; a headless host gets one of its own, shared by every run_build call.
        services.TryAddSingleton<Build.ICompileGate>(_ => new Build.CompileGate());
        // The renders agents started; built only when a host lent the render tools a Blender. Disposed
        // with the server, which cancels a render still running.
        services.TryAddSingleton<BlenderRenderJobs>();

        // Resources delegate to these two, so they must be resolvable services too.
        services.TryAddSingleton<DiagnosticsTools>();
        services.TryAddSingleton<GraphTools>();
    }
}
