// The survey-based commit-message templates live in the app's string resources, English and Romanian.
// Every template the library has a key for is there in both files, its syntax parses, both languages
// use the same arguments, and every plural has its language's forms (two in English, three in
// Romanian: 1 / 2–19 / 20 and up, "de vize").

using System.Globalization;
using System.Xml.Linq;
using Therion.Workspace.History;
using ThIDE.Services;

namespace ThIDE.Tests;

public sealed class CommitMessageTemplateTests
{
    private static Dictionary<string, string> Read(string file)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ThIDE.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return XDocument.Load(Path.Combine(dir!.FullName, "ThIDE", "Resources", file)).Root!.Elements("data")
            .GroupBy(d => (string)d.Attribute("name")!)
            .ToDictionary(g => g.Key, g => (string?)g.Last().Element("value") ?? "");
    }

    public static TheoryData<string, int> Files() => new() { { "Strings.resx", 2 }, { "Strings.ro.resx", 3 } };

    [Theory]
    [MemberData(nameof(Files))]
    public void Every_template_is_there_parses_and_has_its_plural_forms(string file, int forms)
    {
        var texts = Read(file);
        var problems = new List<string>();
        foreach (var key in CommitMessageKeys.Arguments.Keys)
        {
            if (!texts.TryGetValue(key, out var template)) { problems.Add($"{key}: missing"); continue; }
            problems.AddRange(CommitMessageTemplates.Validate(key, template).Select(p => $"{key}: {p}"));
            foreach (var p in CommitMessageTemplates.Placeholders(template).Where(p => p.Contains('|')))
                if (p.Split('|').Length - 1 != forms) problems.Add($"{key}: '{{{p}}}' needs {forms} plural forms");
        }
        Assert.True(problems.Count == 0, file + ":\n" + string.Join("\n", problems));
    }

    [Fact]
    public void Both_languages_use_the_same_arguments()
    {
        var en = Read("Strings.resx");
        var ro = Read("Strings.ro.resx");
        static string Args(string template) => string.Join(",",
            CommitMessageTemplates.Placeholders(template).Select(p => p.Split('|')[0]).Distinct().Order(StringComparer.Ordinal));
        var different = CommitMessageKeys.Arguments.Keys
            .Where(k => en.ContainsKey(k) && ro.ContainsKey(k) && Args(en[k]) != Args(ro[k]))
            .Select(k => $"{k}: en {{{Args(en[k])}}}, ro {{{Args(ro[k])}}}").ToList();
        Assert.True(different.Count == 0, string.Join("\n", different));
    }

    [Theory]
    [InlineData("en", "Add survey Lower passage (20 shots, 94.0 m)")]
    [InlineData("ro", "Adaugă topografia Lower passage (20 de vize, 94,0 m)")]
    public void The_app_renders_from_its_resources(string language, string expected)
    {
        var culture = CultureInfo.GetCultureInfo(language);
        var message = new CommitMessageData(new MessageLine(CommitMessageKeys.AddSurvey,
            [
                new MessageArgument("survey", MessageArgumentKind.Text, "Lower passage"),
                new MessageArgument("shots", MessageArgumentKind.Count, "20"),
                new MessageArgument("length", MessageArgumentKind.Metres, "94.0"),
            ]), []);

        Assert.Equal(expected, CommitMessageRenderer.Render(message, key => GitSurveyService.MessageText(key, culture), culture));
    }
}
