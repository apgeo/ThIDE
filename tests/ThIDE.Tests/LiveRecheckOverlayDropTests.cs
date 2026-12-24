// With live leads alone switched on, the project is re-checked against unsaved buffers only while the
// Leads panel is on screen. Hiding the panel must stop new overlays, never the dropping of old ones: a
// buffer that was closed without saving, or reverted, must not stay in the project model.
// Invented files in a temp folder.

using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Therion.Core;
using Therion.Processing.Abstractions;
using ThIDE.Services;
using Xunit;

namespace ThIDE.Tests;

/// <summary>Tests that set <see cref="PanelPresence"/> (static) run one at a time.</summary>
[CollectionDefinition(nameof(PanelPresenceCollection), DisableParallelization = true)]
public class PanelPresenceCollection { }

[Collection(nameof(PanelPresenceCollection))]
public sealed class LiveRecheckOverlayDropTests
{
    private const string Cave =
        "survey cave\n  centreline\n    1 2 10.0 90 0\n  endcentreline\nendsurvey\n";

    private sealed class StubResolver : IProjectEntryPointResolver
    {
        public ValueTask<EntryPointResolution> ResolveAsync(string pathOrFolder, CancellationToken ct = default)
            => new(new EntryPointResolution(ImmutableArray<string>.Empty, pathOrFolder, ImmutableArray<Diagnostic>.Empty));
    }

    private sealed record Setup(WorkspaceSessionService Session, DocumentService Docs, string CavePath, TempDir Dir);

    private static async Task<Setup> OpenAsync()
    {
        var dir = new TempDir();
        var cave = dir.Write("cave.th", Cave);
        var cfg = dir.Write("cave.thconfig", "source cave.th\n");
        var settings = new FakeSettings(AppSettings.Default with { AutoRecalcLeads = true, ValidateOnType = false });
        var session = new WorkspaceSessionService(new StubSniffer(), settings);
        await session.SetRootAsync(dir.Path);
        Assert.True(await session.SetActiveThconfigAsync(cfg));
        var docs = new DocumentService(new StubResolver(), session, settings);
        await docs.OpenFileAsync(cave);
        return new Setup(session, docs, cave, dir);
    }

    private static async Task WaitUntil(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException(what);
            await Task.Delay(20);
        }
    }

    private static bool Shows(WorkspaceSessionService session, string survey) =>
        session.Model?.SurveysByFullName.ContainsKey(survey) == true;

    // Leads panel on screen: the unsaved edit is overlaid on the project, then the panel is hidden.
    private static async Task EditWhileLeadsShownThenHide(Setup s)
    {
        var doc = s.Docs.Documents.Single();
        doc.DocumentText = Cave.Replace("survey cave", "survey edited", StringComparison.Ordinal);
        Assert.True(doc.IsDirty);
        PanelPresence.Set(PanelPresence.Leads, true);
        await WaitUntil(() => Shows(s.Session, "edited"), "the edit was not overlaid while the Leads panel was shown");
        Assert.True(s.Session.HasOverlays);
        PanelPresence.Set(PanelPresence.Leads, false);
    }

    [Fact]
    public async Task Closing_an_edited_file_without_saving_drops_its_overlay_while_the_leads_panel_is_hidden()
    {
        PanelPresence.Set(PanelPresence.Leads, false);
        var s = await OpenAsync();
        try
        {
            await EditWhileLeadsShownThenHide(s);

            s.Docs.CloseDocument(s.Docs.Documents.Single());

            await WaitUntil(() => !s.Session.HasOverlays && Shows(s.Session, "cave"),
                "the closed buffer stayed overlaid on the project");
            Assert.False(Shows(s.Session, "edited"));
        }
        finally
        {
            PanelPresence.Set(PanelPresence.Leads, false);
            await s.Session.DisposeAsync();
            s.Dir.Dispose();
        }
    }

    [Fact]
    public async Task A_reverted_buffer_is_dropped_when_the_leads_panel_is_shown_again()
    {
        PanelPresence.Set(PanelPresence.Leads, false);
        var s = await OpenAsync();
        try
        {
            await EditWhileLeadsShownThenHide(s);

            var doc = s.Docs.Documents.Single();
            doc.RevertToSaved();
            Assert.False(doc.IsDirty);
            PanelPresence.Set(PanelPresence.Leads, true);

            await WaitUntil(() => !s.Session.HasOverlays && Shows(s.Session, "cave"),
                "the reverted buffer stayed overlaid on the project");
        }
        finally
        {
            PanelPresence.Set(PanelPresence.Leads, false);
            await s.Session.DisposeAsync();
            s.Dir.Dispose();
        }
    }
}
