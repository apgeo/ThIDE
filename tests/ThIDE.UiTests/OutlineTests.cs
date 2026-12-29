using System.Text;

namespace ThIDE.UiTests;

/// <summary>The Outline of a large sketch opens folded, and what the reader unfolds stays so over a save.</summary>
public class OutlineTests
{
    private const string Scrap = "#Outline.Tree >> role:Text";
    private const string Line = "#Outline.Tree >> role:Text;name:line wall";

    [UiFact]
    public async Task A_large_sketch_opens_folded_and_keeps_an_unfolded_scrap_over_a_save()
    {
        var dir = ThideApp.CopyFixture("demo-cave");
        await File.WriteAllTextAsync(Path.Combine(dir, "small.th2"), Sketch("tiny", 3));
        var large = Path.Combine(dir, "large.th2");
        await File.WriteAllTextAsync(large, Sketch("big", 520));
        await using var app = await ThideApp.StartAsync(dir, "small.th2", "large.th2");
        await app.WaitAsync("role:TabItem;name:large.th2;state:selected");
        await app.MenuAsync("View > Outline");
        await app.WaitAsync("#Outline.Tree");
        await app.WaitAsync(Scrap + ";name:scrap big");
        Assert.False(await app.ExistsAsync(Line), "a large sketch must open folded");

        await app.InvokeAsync("#Outline.Tree >> #PART_ExpandCollapseChevron");
        await app.WaitAsync(Line);
        await app.KeyAsync("type:TextArea", "Ctrl+End");
        await app.TypeAsync("# note\n");
        await app.KeyAsync("type:TextArea", "Ctrl+S");
        for (int i = 0; i < 80 && !(await File.ReadAllTextAsync(large)).Contains("# note"); i++) await Task.Delay(250);
        Assert.Contains("# note", await File.ReadAllTextAsync(large));
        await Task.Delay(1000); // the outline follows the text a moment later
        Assert.True(await app.ExistsAsync(Line), "saving must not fold what the reader unfolded");

        await app.InvokeAsync("role:TabItem;name:small.th2");
        await app.WaitAsync(Scrap + ";name:scrap tiny");
        Assert.True(await app.ExistsAsync(Line), "a small sketch must open unfolded");
    }

    private static string Sketch(string id, int lines)
    {
        var sb = new StringBuilder("encoding utf-8\nscrap ").Append(id).Append(" -projection plan\n");
        for (int i = 0; i < lines; i++) sb.Append("line wall -id l").Append(i).Append("\n  0 0\n  10 10\nendline\n");
        return sb.Append("endscrap\n").ToString();
    }
}
