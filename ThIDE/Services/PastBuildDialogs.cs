// What "build the project as it was" asks: which version, which of its configurations, and whether the
// commands it would run may run.

using System.Collections.Generic;
using System.Threading.Tasks;
using Therion.Build.Isolation;

namespace ThIDE.Services;

/// <summary>What to do with the commands an old version would run while it compiles.</summary>
public enum PastCommandsAnswer { Cancel, BuildWithout, Run }

public interface IPastBuildDialogs
{
    /// <summary>The version to build (a revision and what to call it); null when cancelled.</summary>
    Task<PastVersionChoice?> PickVersionAsync(IReadOnlyList<PastVersionChoice> versions);
    /// <summary>Which configuration to build; null when cancelled.</summary>
    Task<string?> PickConfigurationAsync(string version, IReadOnlyList<string> configurations, string? preferred);
    /// <summary>The old version would run <paramref name="commands"/>.</summary>
    Task<PastCommandsAnswer> AskCommandsAsync(string version, IReadOnlyList<ProjectCommand> commands);
}
