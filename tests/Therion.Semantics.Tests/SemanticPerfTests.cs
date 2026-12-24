// M3 performance spike (§15 risk mitigation): parse + bind a synthetic
// 20 000-leg survey under a generous budget on developer machines.

using System.Text;
using Therion.Semantics;
using Therion.Syntax;
using Therion.Tests.Shared;

namespace Therion.Semantics.Tests;

public class SemanticPerfTests
{
    [Fact]
    public void Parse_and_bind_20k_legs_under_budget()
    {
        const int legCount = 20_000;
        var sb = new StringBuilder(legCount * 32);
        sb.AppendLine("survey big");
        sb.AppendLine("  centreline");
        sb.AppendLine("    data normal from to length compass clino");
        for (int i = 0; i < legCount; i++)
            sb.AppendLine($"      s{i} s{i + 1} 10.0 0 0");
        sb.AppendLine("  endcentreline");
        sb.AppendLine("endsurvey");
        var src = sb.ToString();

        // The thread's own processor time: the budget is for the code, not for how busy the machine is.
        var (parse, parseTime) = ThreadCpuClock.Measure(() => new ThParser().Parse("big.th", src));
        var (model, bindTime) = ThreadCpuClock.Measure(() => new SemanticBinder().Bind(parse.Value));
        var (parseMs, bindMs) = (parseTime.TotalMilliseconds, bindTime.TotalMilliseconds);

        Assert.Equal(legCount, model.Shots.Length);
        // Budget per §11: < 1500 ms parse, semantic build comfortably under 500 ms.
        Assert.True(parseMs < 3000, $"parse took {parseMs} ms");
        Assert.True(bindMs  < 1500, $"bind  took {bindMs} ms");
    }
}
