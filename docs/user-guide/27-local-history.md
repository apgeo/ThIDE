# 27. Local history

> [← Back to the User Guide home](README.md) · [ThIDE project home](../../README.md)

ThIDE can keep the earlier versions of your project's files on your computer, by itself, every time a
file is saved. When an edit went wrong, a file was deleted, or a pull replaced something you had not
committed, you can look at the earlier versions, compare them and put one back. It works in any project,
with or without [git](26-git.md).

**It is off until you turn it on**: for the open project, with **Turn On for This Project** in **File →
Local History…**, or for every project, in [Settings → Local History](#settings-and-deleting-it). Only
what changes after that is kept.

> **What is stored, and where.** The versions are full copies of your survey files, **including
> coordinates and notes**. They are kept outside the project, in ThIDE's data folder in your user
> account, unencrypted. They are never committed, synced or zipped with the project, and they stay on
> the computer after you delete or move the project, until they are too old or you
> [delete them](#settings-and-deleting-it). Think of this on a shared or borrowed computer.

Local history is a safety net, not a backup: it is on the same disk as the project. Keep copies of
your survey data somewhere else too.

---

## See the versions of a file

Open the file and choose **File → Local History…**. The same command is in the context menu of the
editor, of the file's tab and of a file in the Workspace Explorer, and in the command palette
(**Ctrl+Shift+P**).

The window lists the versions, newest first, with the time, what happened (*Saved*, *Before git changed
it*, *Changed by the assistant*, *Changed by another program*…) and the size. **The file now** marks the version the file on disk holds.
A line that starts with *Before* is what ThIDE found in the file before that change, for example
an edit made in another program. The window can stay open: a new save appears in it.

- **Compare with Current** shows the selected version beside the file as it is now, unsaved edits
  included, in the diff window. You can edit the right side there.
- **Compare the Two Selected** compares two versions with each other: select the second one with
  Ctrl+click.
- **Restore** puts the selected version back, byte for byte, with its original encoding and line
  endings. What the file holds now is kept as a version first, so a restore can be undone: restore the
  version below it. If the file is open with unsaved changes, ThIDE asks first and keeps that text as a
  version too. If the present content cannot be kept, for example because the disk is full, nothing is
  restored.

Files that are not text (a scanned sketch) can be restored but not compared.

## Bring back a deleted or renamed file

**File → Deleted or Renamed Files…** lists the files of the open project that have versions and are no
longer there. It is also in the context menu of a folder in the Workspace Explorer. Each line says since
when the file is gone, if ThIDE or git removed it, and the time of its last version. If another file of
the project has exactly the same content now, the line names it: the file was probably renamed or moved.

**Bring Back** writes the last version to the old place and opens it. **Show Versions…** lists the
earlier ones.

## What is kept

| | |
|---|---|
| **Every save in ThIDE** | Save, Save All, Save As, automatic saves. The first time, also what was in the file before. |
| **Tools that change files** | Rename, Replace in Files, Format All, Renumber, Link Survey File, fixes, imports, Undo Multi-File Change. |
| **The assistant** | Each change it makes, and the file before it. |
| **Git, when run by ThIDE** | Discard, pull and Sync, merge, switching branches, putting changes aside: the files with changes you had not committed, and the Therion files before and after. |
| **Deletes in the Workspace Explorer** | The file, or the files of the folder, before they go. |
| **Sketches (`.th2`) edited in another program** | A sketch of the open project, each time Mapiah or another editor saves it while ThIDE is open; also what was in it before **Edit with Mapiah** opened it. |
| **Exports** | Only the file an export writes over. |

The same content is stored only once, compressed, and saving without a change adds nothing.

**Not kept:**

- Changes made by **other programs** (another editor, git in a terminal, your hooks and tasks) to files
  other than sketches, at the moment they make them. The version ThIDE finds is kept when ThIDE next writes the file.
- **Files Therion generates**: `.lox`, `.3d`, `.pdf`, `.svg`, logs and the like.
- Files over the size limit, git's own folder, and temporary files.
- Files outside the project folder, except Therion source files (`.th`, `.th2`, `.thconfig`) that you
  edit in ThIDE.
- Read-only copies of a project opened from a tag.

Recording never holds up or fails a save. If a version cannot be written (the disk is almost full, the
folder is not writable), the file is saved as usual and ThIDE tells you once; the reason is in **Settings
→ Local History**. Two ThIDE windows on the same project share one history.

## Settings, and deleting it

**Settings → Local History**:

| Setting | Default |
|---|---|
| **Keep versions of the files of every project, at every save** | Off. Turning it off again keeps the versions there are; they can still be viewed and restored until they are too old. |
| **For the open project** | *As set above*; or *Keep versions* or *Do not keep versions* for this project, whatever the others have. |
| **Keep versions for (days)** | 30 |
| **Space for all projects together (MB)** | 500 |
| **Skip files larger than (MB)** | 10 |

Versions older than the limit are removed, the newest one of a file too. Over the space limit the oldest
versions go first, whatever project they belong to; the last version of a deleted file goes after the
others, and the newest version of a file that still exists stays until it is too old.

The page also shows the folder, the space used, and two buttons that ask before they act:

- **Delete Local History of This Project…** removes all versions of the open project's files.
- **Delete Local History of All Projects…** removes everything.

Your files themselves are not touched. Deleting the versions cannot be undone.

---

Next: [About this guide →](about-this-guide.md)
