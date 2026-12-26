// The one place that says "ThIDE is about to change this file" and "this file now holds these bytes".
// SourceFileIo announces its own writes; code that writes, copies over or deletes a project file by
// other means wraps that in Track. Nobody listening (the CLI, a server): nothing happens.
// An observer can never stop, change or fail the write it is told about.

using System.Collections.Immutable;

namespace Therion.Workspace.Editing;

/// <summary>Why a file changed. The names are stored in the local history, so they are not renamed.</summary>
public enum FileChangeCause
{
    /// <summary>A command that edits files: format, refactoring, a fix, Replace in Files.</summary>
    Edit,
    /// <summary>A save from the editor.</summary>
    Save,
    /// <summary>Undo or redo of an operation on several files.</summary>
    Undo,
    /// <summary>The assistant, or another program through the MCP server.</summary>
    Assistant,
    /// <summary>A file written by an import or a scaffold.</summary>
    Import,
    /// <summary>A file generated from the project (a table, a report, the single .th).</summary>
    Export,
    /// <summary>Git: pull, merge, switch of branch, discard…</summary>
    Git,
    /// <summary>A version put back from the local history.</summary>
    Restore,
    /// <summary>The file was deleted.</summary>
    Delete,
    /// <summary>Another program changed the file (a sketch edited in Mapiah).</summary>
    Outside,
    /// <summary>Not a change on disk: the unsaved text of an editor, kept before it was replaced.</summary>
    Unsaved,
}

/// <summary>Told about every write ThIDE makes to a file. Called on the writing thread: be quick.</summary>
public interface IFileChangeObserver
{
    /// <summary>The file is about to be written over or deleted; what it holds now can still be read.</summary>
    void Changing(string path, FileChangeCause cause);

    /// <summary>The file now holds <paramref name="content"/>; null when it was deleted. The array is not to be changed.</summary>
    void Changed(string path, byte[]? content, FileChangeCause cause);
}

public static class FileChanges
{
    private static ImmutableArray<IFileChangeObserver> _observers = [];
    private static readonly AsyncLocal<FileChangeCause?> Ambient = new();

    /// <summary>Tells <paramref name="observer"/> about every write until the result is disposed.</summary>
    public static IDisposable Observe(IFileChangeObserver observer)
    {
        ImmutableInterlocked.Update(ref _observers, list => list.Add(observer));
        return new Scope(() => ImmutableInterlocked.Update(ref _observers, list => list.Remove(observer)));
    }

    /// <summary>The cause of the writes made until the result is disposed, also in the tasks started meanwhile.</summary>
    public static IDisposable Because(FileChangeCause cause)
    {
        var outer = Ambient.Value;
        Ambient.Value = cause;
        return new Scope(() => Ambient.Value = outer);
    }

    /// <summary>
    /// Announces a write (or delete) of <paramref name="path"/> that does not go through
    /// <see cref="SourceFileIo"/>: create it before the write, dispose it after.
    /// </summary>
    public static IDisposable Track(string path, FileChangeCause? cause = null)
    {
        if (_observers.IsEmpty) return Scope.Empty;
        var why = cause ?? Ambient.Value ?? FileChangeCause.Edit;
        Changing(path, why);
        return new Scope(() =>
        {
            byte[]? content;
            try { content = File.Exists(path) ? File.ReadAllBytes(path) : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
            Changed(path, content, why);
        });
    }

    internal static void Changing(string path, FileChangeCause? cause = null)
    {
        foreach (var o in _observers)
            try { o.Changing(path, cause ?? Ambient.Value ?? FileChangeCause.Edit); }
            catch (Exception) { /* an observer must never stop a write */ }
    }

    internal static void Changed(string path, byte[]? content, FileChangeCause? cause = null)
    {
        foreach (var o in _observers)
            try { o.Changed(path, content, cause ?? Ambient.Value ?? FileChangeCause.Edit); }
            catch (Exception) { /* the file is written; an observer cannot undo that */ }
    }

    private sealed class Scope(Action? end) : IDisposable
    {
        public static readonly Scope Empty = new(null);
        private Action? _end = end;
        public void Dispose() => Interlocked.Exchange(ref _end, null)?.Invoke();
    }
}
