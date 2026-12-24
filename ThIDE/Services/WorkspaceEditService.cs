using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Therion.Workspace.Editing;
using ThIDE.ViewModels.Docking;

namespace ThIDE.Services;

/// <param name="Problems">Why the batch was refused; nothing was written (or everything was rolled back).</param>
/// <param name="Error">An I/O failure part-way through; what was written has been rolled back.</param>
/// <param name="Written">Every path created, copied or edited, in the order it happened.</param>
/// <param name="Changes">On success, every file's text before and after, for a workspace undo record.</param>
/// <param name="Failure">The exception behind <paramref name="Error"/>, for a "Copy details" button.</param>
public sealed record EditOutcome(
    IReadOnlyList<EditProblem> Problems,
    string? Error,
    IReadOnlyList<string> Written,
    IReadOnlyList<FileChange>? Changes = null,
    Exception? Failure = null)
{
    public bool Success => Problems.Count == 0 && Error is null;

    /// <summary>Why the batch failed, in the UI language: the I/O error's reason, or one line per refused file.</summary>
    public string Describe() =>
        Failure is not null ? string.Format(ThIDE.Resources.Tr.Get("Edit_IoFailed"), ThIDE.Resources.IoErrorText.Reason(Failure))
        : Error ?? string.Join("; ", Problems.Select(p =>
            string.Format(ThIDE.Resources.Tr.Get("Edit_Problem" + p.Kind), Path.GetFileName(p.FilePath))));
}

/// <summary>
/// The one way in-app features write Therion files. Edits to a file open in the editor go into its
/// buffer as one undo step (and are saved when the buffer was clean, so the editor and the disk stay
/// in step); every other file is rewritten on disk as a save would write it (its own encoding, or the one an
/// edited `encoding` line now declares). All-or-nothing: everything is
/// checked first, and a failure while writing rolls back what was already written. Must be called on
/// the UI thread: it reads and changes open documents.
/// </summary>
public interface IWorkspaceEditService
{
    Task<EditOutcome> ApplyAsync(EditBatch batch, CancellationToken ct = default);
}

public sealed class WorkspaceEditService(IDocumentService documents, IWorkspaceSession session) : IWorkspaceEditService
{
    public async Task<EditOutcome> ApplyAsync(EditBatch batch, CancellationToken ct = default)
    {
        var open = OpenDocumentsByPath(documents.Documents);
        var onDisk = new Dictionary<string, SourceFile>(StringComparer.Ordinal);
        var encoded = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var problems = new List<EditProblem>();

        EditBatchCheck check;
        try
        {
            check = EditBatchChecker.Check(batch, CurrentText, p => File.Exists(p) || Directory.Exists(p), File.Exists);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new EditOutcome([], ex.Message, [], Failure: ex);
        }
        problems.AddRange(check.Problems);
        if (problems.Count == 0)
        {
            foreach (var group in batch.Edits)
            {
                var doc = open.GetValueOrDefault(Key(group.FilePath));
                if (doc is { IsDirty: true })
                {
                    // The edit can only go into the buffer; a reload would not see it.
                    if (batch.RequiresWorkspaceReload) problems.Add(new(group.FilePath, EditProblemKind.UnsavedChanges));
                    continue;
                }
                // Clean or closed: the file on disk is rewritten, in its own encoding.
                if (!onDisk.TryGetValue(group.FilePath, out var file))
                {
                    problems.Add(new(group.FilePath, EditProblemKind.Unreadable));
                    continue;
                }
                if (doc is not null && !string.Equals(doc.DocumentText, file.Text, StringComparison.Ordinal))
                    problems.Add(new(group.FilePath, EditProblemKind.OpenBufferDiffers));
                else
                {
                    // Saved the way it will be read back (an edited `encoding` line takes effect),
                    // like a save from the editor.
                    try { encoded[group.FilePath] = SourceFileIo.EncodeForSave(file.Path, check.NewTexts[group.FilePath], SourceFileIo.FormatOf(file)).Bytes; }
                    catch (UnrepresentableCharacterException ex)
                    {
                        problems.Add(new(group.FilePath, ex is UndecodableBytesException ? EditProblemKind.Undecodable : EditProblemKind.Unencodable));
                    }
                }
            }
        }
        if (problems.Count > 0) return new EditOutcome(problems, null, []);

        // A file another editor (Mapiah) holds unsaved edits for is only written when the user agrees.
        var toWrite = batch.Edits.Where(g => open.GetValueOrDefault(Key(g.FilePath)) is not { IsDirty: true }).Select(g => g.FilePath)
            .Concat(batch.Creates.Select(c => c.FilePath)).Concat(batch.Copies.Select(c => c.DestinationPath)).ToList();
        if (!await session.ConfirmSelfWriteAsync(toWrite).ConfigureAwait(true))
            return new EditOutcome([], ThIDE.Resources.Tr.Get("MapiahLink_WriteCancelled"), []);

        // Disk first, with an undo record for each step; buffers last (they cannot fail now: the
        // checks above ran against the same text on the same thread).
        var written = new List<string>();
        var changes = new List<FileChange>();
        var undo = new Stack<Action>();
        try
        {
            foreach (var create in batch.Creates)
            {
                CreateDirectoryFor(create.FilePath, undo);
                session.WriteOwn(create.FilePath, () => SourceFileIo.Create(create.FilePath, create.Content));
                undo.Push(() => session.WriteOwn(create.FilePath, () => DeleteFile(create.FilePath)));
                written.Add(create.FilePath);
                changes.Add(new FileChange(create.FilePath, null, create.Content) { Created = File.ReadAllBytes(create.FilePath) });
            }
            foreach (var copy in batch.Copies)
            {
                CreateDirectoryFor(copy.DestinationPath, undo);
                bool existed = File.Exists(copy.DestinationPath);
                session.WriteOwn(copy.DestinationPath, () =>
                {
                    try
                    {
                        using (FileChanges.Track(copy.DestinationPath, FileChangeCause.Import))
                            File.Copy(copy.SourcePath, copy.DestinationPath, overwrite: false);
                    }
                    catch when (!existed)
                    {
                        // A copy that fails part-way leaves a partial file of ours behind.
                        try { File.Delete(copy.DestinationPath); } catch { /* reporting the copy failure matters more */ }
                        throw;
                    }
                });
                undo.Push(() => session.WriteOwn(copy.DestinationPath, () => DeleteFile(copy.DestinationPath)));
                written.Add(copy.DestinationPath);
                changes.Add(new FileChange(copy.DestinationPath, null, "") { Created = File.ReadAllBytes(copy.DestinationPath) });
            }
            foreach (var group in batch.Edits)
            {
                if (open.GetValueOrDefault(Key(group.FilePath)) is { IsDirty: true }) continue;
                var file = onDisk[group.FilePath];
                var original = File.ReadAllBytes(file.Path);
                session.WriteOwn(file.Path, () => SourceFileIo.WriteOver(file.Path, encoded[group.FilePath]));
                undo.Push(() => session.WriteOwn(file.Path, () => SourceFileIo.WriteOver(file.Path, original)));
                written.Add(group.FilePath);
                changes.Add(new FileChange(group.FilePath, file.Text, check.NewTexts[group.FilePath]));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UnrepresentableCharacterException)
        {
            while (undo.Count > 0)
            {
                try { undo.Pop()(); } catch (Exception) { /* best effort: report the original failure */ }
            }
            return new EditOutcome([], ex.Message, [], Failure: ex);
        }

        foreach (var group in batch.Edits)
        {
            if (!open.TryGetValue(Key(group.FilePath), out var doc)) continue;
            bool wasDirty = doc.IsDirty;
            var before = doc.DocumentText;
            doc.ApplyEdits(group.Edits);
            if (wasDirty)
            {
                written.Add(group.FilePath);
                changes.Add(new FileChange(group.FilePath, before, check.NewTexts[group.FilePath]) { BufferOnly = true });
            }
            else doc.SetText(check.NewTexts[group.FilePath], reparse: false); // on disk already; ApplyEdits scheduled the reparse
        }

        if (batch.RequiresWorkspaceReload && session.ActiveThconfig is { } active)
            await session.SetActiveThconfigAsync(active.FullPath, ct).ConfigureAwait(true);

        return new EditOutcome([], null, written, changes);

        static void DeleteFile(string path)
        {
            using (FileChanges.Track(path)) File.Delete(path);
        }

        // Creates the missing folders above a new file, each with an undo that removes it again if empty.
        static void CreateDirectoryFor(string path, Stack<Action> undo)
        {
            var missing = new List<string>();
            for (var dir = Path.GetDirectoryName(path); !string.IsNullOrEmpty(dir) && !Directory.Exists(dir); dir = Path.GetDirectoryName(dir))
                missing.Add(dir);
            for (int i = missing.Count - 1; i >= 0; i--)   // outermost first, so the innermost is undone first
            {
                var dir = missing[i];
                Directory.CreateDirectory(dir);
                undo.Push(() => { if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); });
            }
        }

        // Open documents answer with their buffer; closed ones are read (and remembered) from disk.
        // A clean open document is read from disk too, so its disk text can be compared above.
        string? CurrentText(string path)
        {
            open.TryGetValue(Key(path), out var d);
            if (d is { IsDirty: true }) return d.DocumentText;
            if (!File.Exists(path)) return d?.DocumentText;
            var file = SourceFileIo.Read(path);
            onDisk[path] = file;
            return d?.DocumentText ?? file.Text;
        }
    }

    /// <summary>Open documents keyed by full path, so a planner's path and a tab's path compare equal.</summary>
    internal static Dictionary<string, FileDocumentViewModel> OpenDocumentsByPath(IEnumerable<FileDocumentViewModel> docs)
    {
        var map = new Dictionary<string, FileDocumentViewModel>(StringComparer.Ordinal);
        foreach (var d in docs.Where(d => !string.IsNullOrEmpty(d.FilePath) && Path.IsPathRooted(d.FilePath)))
            map.TryAdd(Key(d.FilePath), d);
        return map;
    }

    private static string Key(string path)
    {
        var full = FilePaths.Full(path);
        return OperatingSystem.IsLinux() ? full : full.ToUpperInvariant();
    }
}
