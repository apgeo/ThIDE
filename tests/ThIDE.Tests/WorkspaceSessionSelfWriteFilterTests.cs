using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ThIDE.Services;

namespace ThIDE.Tests;

/// <summary>
/// The self-write mark exists so the IDE's own save is not reported as an external edit. It must not
/// also hide a genuine external write that follows the save shortly afterwards (a save hook that
/// post-processes the file, an agent that saves and then edits).
/// </summary>
public class WorkspaceSessionSelfWriteFilterTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task External_write_shortly_after_own_save_is_reported()
    {
        using var dir = new TempDir();
        var tracked = dir.Write("a.th", "survey a\nendsurvey\n");
        var thconfig = dir.Write("cave.thconfig", "encoding utf-8\nsource a.th\n");

        await using var session = new WorkspaceSessionService(new StubSniffer(), new FakeSettings());
        await session.SetRootAsync(dir.Path);
        Assert.True(await session.SetActiveThconfigAsync(thconfig));
        Assert.True(session.Covers(tracked));

        var reported = new List<ExternalFileChange>();
        var hookReported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.ExternalFileChanged += (_, e) => { lock (reported) reported.Add(e); hookReported.TrySetResult(); };

        // The IDE's own save. Wait until the watcher has delivered its event, so the next write is a
        // separate event and not one the watcher's debounce merges into the save (that merge is a
        // known limit of the mark, not what this test is about).
        session.WriteOwn(tracked, () => File.WriteAllText(tracked, "survey a\n# saved by the IDE\nendsurvey\n"));
        await WaitUntil(() => !session.IsSelfWriteUnseen(tracked));
        Assert.False(session.IsSelfWriteUnseen(tracked), "the watcher never delivered the IDE's own save");
        lock (reported) Assert.Empty(reported);

        // Somebody else rewrites the file right after (a post-save hook, an agent's edit).
        File.WriteAllText(tracked, "survey a\n# rewritten by a hook\nendsurvey\n");
        await Task.WhenAny(hookReported.Task, Task.Delay(Patience));

        lock (reported)
            Assert.True(reported.Count > 0, "the external write after the IDE's own save raised no ExternalFileChanged");
    }

    /// <summary>A session on a project of one file, and what it reports as changed outside, by the file's text then.</summary>
    private static async Task<(WorkspaceSessionService Session, string Tracked, List<string> Reported)> OpenAsync(TempDir dir)
    {
        var tracked = dir.Write("a.th", "survey a\nendsurvey\n");
        var thconfig = dir.Write("cave.thconfig", "encoding utf-8\nsource a.th\n");
        var session = new WorkspaceSessionService(new StubSniffer(), new FakeSettings());
        await session.SetRootAsync(dir.Path);
        Assert.True(await session.SetActiveThconfigAsync(thconfig));
        var reported = new List<string>();
        session.ExternalFileChanged += (_, e) => { lock (reported) reported.Add(e.Deleted ? "deleted" : File.ReadAllText(e.Path)); };
        return (session, tracked, reported);
    }

    // The watcher's event can come at any moment: these tests raise it themselves at the moment that matters.
    // (The session's own watcher may raise the same event as well, which must change nothing.)

    [Fact]
    public async Task A_late_event_of_an_earlier_outside_change_does_not_use_up_the_mark_of_the_save()
    {
        using var dir = new TempDir();
        var (session, tracked, reported) = await OpenAsync(dir);
        await using var _ = session;

        File.WriteAllText(tracked, "survey a\n# theirs, before\nendsurvey\n");
        session.WriteOwn(tracked, () =>
        {
            session.FileEventForTests(tracked);   // still the outside change
            File.WriteAllText(tracked, "survey a\n# saved by the IDE\nendsurvey\n");
        });
        session.FileEventForTests(tracked);

        lock (reported) Assert.Equal(["survey a\n# theirs, before\nendsurvey\n"], reported);
    }

    [Fact]
    public async Task A_save_is_never_reported_however_often_and_whenever_its_event_comes()
    {
        using var dir = new TempDir();
        var (session, tracked, reported) = await OpenAsync(dir);
        await using var _ = session;

        for (int i = 0; i < 3; i++)
        {
            session.WriteOwn(tracked, () =>
            {
                session.FileEventForTests(tracked);                  // the save before this one
                File.WriteAllText(tracked, "survey a\n");
                session.FileEventForTests(tracked);                  // half written
                File.WriteAllText(tracked, $"survey a\n# save {i}\nendsurvey\n");
            });
            if (i == 1) await Task.Delay(3200);                      // an event that comes seconds later is still the save's
            session.FileEventForTests(tracked);
            session.FileEventForTests(tracked);
        }
        lock (reported) Assert.Empty(reported);

        File.WriteAllText(tracked, "survey a\n# theirs\nendsurvey\n");
        session.FileEventForTests(tracked);
        lock (reported) Assert.Equal(["survey a\n# theirs\nendsurvey\n"], reported);
    }

    [Fact]
    public async Task An_outside_change_is_reported_after_a_save_that_failed_and_after_a_save_whose_event_it_overtook()
    {
        using var dir = new TempDir();
        var (session, tracked, reported) = await OpenAsync(dir);
        await using var _ = session;

        Assert.Throws<IOException>(() => session.WriteOwn(tracked, () => throw new IOException("disk full (injected)")));
        File.WriteAllText(tracked, "survey a\n# theirs\nendsurvey\n");
        session.FileEventForTests(tracked);
        lock (reported) Assert.Equal(["survey a\n# theirs\nendsurvey\n"], reported);

        // One event for both writes, the save's and the one right after it: of the same length, and within
        // one tick of the file system's clock (some 15 ms on Windows).
        session.WriteOwn(tracked, () => File.WriteAllText(tracked, "survey a\n# saved by the IDE\nendsurvey\n"));
        var saved = File.GetLastWriteTimeUtc(tracked);
        File.WriteAllText(tracked, "survey a\n# a hook's version\nendsurvey\n");
        File.SetLastWriteTimeUtc(tracked, saved);
        session.FileEventForTests(tracked);
        lock (reported) Assert.Equal("survey a\n# a hook's version\nendsurvey\n", reported[^1]);
    }

    /// <summary>A write announced and never ended would hide every later outside change of the file.</summary>
    [Fact]
    public void Writers_announce_their_writes_through_WriteOwn_only()
    {
        var app = Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "ThIDE");
        var alone = Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories)
            .Where(f => Path.GetFileName(f) != "WorkspaceSessionService.cs" && File.ReadAllText(f).Contains("SuppressSelfWrite(", StringComparison.Ordinal))
            .Select(Path.GetFileName);
        Assert.Empty(alone);

        static string Here([System.Runtime.CompilerServices.CallerFilePath] string here = "") => here;
    }

    // A chmod fires inotify's attribute event, which the watcher reports like a write; it used to raise
    // "modified outside the editor" (and a reload) for a file whose text had not changed.
    [Fact]
    public async Task A_permission_change_is_not_reported_and_a_later_edit_is()
    {
        if (OperatingSystem.IsWindows()) return;   // the attribute event is the Linux/macOS watcher's
        using var dir = new TempDir();
        var tracked = dir.Write("a.th", "survey a\nendsurvey\n");
        var thconfig = dir.Write("cave.thconfig", "encoding utf-8\nsource a.th\n");

        await using var session = new WorkspaceSessionService(new StubSniffer(), new FakeSettings());
        await session.SetRootAsync(dir.Path);
        Assert.True(await session.SetActiveThconfigAsync(thconfig));
        Assert.True(session.Covers(tracked));

        var reported = new List<ExternalFileChange>();
        var any = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = 0;
        session.FileSystemChanged += (_, _) => Interlocked.Increment(ref seen);
        session.ExternalFileChanged += (_, e) => { lock (reported) reported.Add(e); any.TrySetResult(); };

        File.SetUnixFileMode(tracked, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        try
        {
            await WaitUntil(() => Volatile.Read(ref seen) > 0);   // the watcher delivered the chmod
            Assert.True(Volatile.Read(ref seen) > 0, "the watcher never reported the chmod");
            await Task.Delay(500);
            lock (reported) Assert.Empty(reported);

            File.SetUnixFileMode(tracked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            File.WriteAllText(tracked, "survey a\n# edited elsewhere\nendsurvey\n");
            await Task.WhenAny(any.Task, Task.Delay(Patience));
            lock (reported) Assert.Contains(reported, e => e.Path == Path.GetFullPath(tracked) && !e.Deleted);
        }
        finally { File.SetAttributes(tracked, FileAttributes.Normal); }
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var until = DateTime.UtcNow + Patience;
        while (!condition() && DateTime.UtcNow < until) await Task.Delay(20);
    }
}
