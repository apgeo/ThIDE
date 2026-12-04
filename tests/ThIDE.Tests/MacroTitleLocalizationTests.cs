// The built-in macros are defined in English in Therion.Mcp (the headless `therion-mcp macro` reads
// them too); the app shows their titles and descriptions in the UI language. A user or project macro
// that takes a built-in's name keeps the text its own file gives.

using System.Globalization;
using Therion.Mcp.Dispatch;
using ThIDE.Services;

namespace ThIDE.Tests;

[Collection(UiLanguageCollection.Name)]
public sealed class MacroTitleLocalizationTests
{
    private static readonly CultureInfo Ro = new("ro-RO");

    [Fact]
    public void Every_built_in_macro_has_a_Romanian_title_and_description()
    {
        UiLanguageCollection.In(Ro, () =>
        {
            foreach (var macro in MacroCatalog.BuiltIns)
            {
                var shown = MacroService.Localized(macro);
                Assert.NotEqual(macro.Title, shown.Title);
                Assert.NotEqual(macro.Description, shown.Description);
                Assert.Equal(macro.Steps, shown.Steps);
            }
        });
    }

    [Fact]
    public void A_built_in_title_follows_the_UI_language_and_a_users_macro_keeps_its_own()
    {
        var builtIn = MacroCatalog.BuiltIns.Single(m => m.Name == "release-check");
        var users = builtIn with { Title = "My release check" };

        UiLanguageCollection.In(Ro, () =>
        {
            Assert.Equal("Verificare înainte de publicare", MacroService.Localized(builtIn).Title);
            Assert.Equal("My release check", MacroService.Localized(users).Title);
        });
        UiLanguageCollection.In(CultureInfo.InvariantCulture, () =>
            Assert.Equal("Release check", MacroService.Localized(builtIn).Title));
    }
}
