# 25. Projects kept in git

> [← Back to the User Guide home](README.md) · [ThIDE project home](../../README.md)

Many clubs keep a cave project in a [git](https://git-scm.com) repository, so that everyone's
surveys end up in one place with a full history. The shared copy can be on a hosting service
(GitHub, GitLab, Gitea, Bitbucket), on a club server reached over SSH, or in a folder: a USB stick,
a network share, an expedition laptop. A camp with no internet can sync between laptops and push
upstream once it is back online.

ThIDE shows which branch you are on, which files you changed since the last commit and what exactly
changed in each, and it shares your work with one button, **Sync**. You never need a terminal for
the everyday work; if you already use git in one, ThIDE respects your settings (name, credential
helpers, SSH configuration) and leaves alone anything it did not start.

---

## What you need

- **git itself.** On Linux and macOS it is usually installed already. On Windows, install
  [Git for Windows](https://git-scm.com/downloads). ThIDE needs git 2.25 or later. The Welcome page
  lists git with the other tools, with its version or *not detected*. If git is installed somewhere
  ThIDE does not look, give its path in **Settings → External Tools**.
- On macOS, ThIDE uses Homebrew's git first. Apple's own `/usr/bin/git` is used only once the
  command-line developer tools are installed (`xcode-select --install`), so that ThIDE never makes
  macOS pop up its "install the tools" window.

## Allowing git in a folder

Git started inside a repository also runs programs that the repository's own settings name (in
`.git/config`). A repository you downloaded could name anything there. So ThIDE runs **no git at
all** in a folder until you allow it:

1. Open the project folder. If it is inside a git repository, the status bar shows
   **Allow git here** at its left end.
2. Click it, read the question, and choose **Allow git**.

ThIDE remembers the answer for that folder (in the same `trust.json` file that keeps the
"trust this folder" answers). Allowing git does **not** trust the project's `.thide` hooks, tasks or
macros: they still ask separately, the first time they would run.

A folder ThIDE cloned or put under git itself is allowed without asking, since its `.git/config`
came from ThIDE. The list of allowed folders is in **Settings → Git**, where each one can be
removed again.

## The status bar

Once git is allowed, the left end of the status bar shows the branch and how it stands against
its upstream branch:

| Shown | Meaning |
|---|---|
| `main ↑2 ↓1` | On branch `main`; 2 commits here are not on the upstream yet, and the upstream has 1 you do not have (as of the last fetch). |
| `main` | No upstream branch is set (the tooltip says so). |
| `detached at 1a2b3c4` | No branch is checked out, only a commit. |
| `… · Merging` | A merge (or rebase, cherry-pick, revert) was started outside ThIDE and is not finished. |
| `2 in conflict` (red) | Files with merge conflicts. |
| `… · offline` | The remote could not be reached at the last fetch or push. Your work is safe in your local commits; Sync again when you are back online. The tooltip has git's own words. |

Click it to open the Source Control panel. Hover over it for the details.

## Colours and letters in the Explorer

Each file in the Workspace Explorer gets a colour and a letter, the way VS Code shows them. The
letter means the same in every theme, so the colours are never the only clue:

| State | Letter | Colour |
|---|---|---|
| Unchanged since the last commit | — | normal |
| Modified | M | amber |
| Added (new and staged) | A | green |
| New, not yet in git (untracked) | U | green |
| Deleted | D | red, struck through |
| Renamed | R | green |
| In conflict | ! | red |
| Ignored by `.gitignore` | — | dimmed |

A folder takes the colour of its most urgent file inside (conflict, then modified, then new) and
shows a dot. Open editor tabs use the same colour as the file's name.

The view refreshes by itself when files change on disk, when git's own files change (a commit, a
checkout or a fetch made in a terminal), and when you come back to the ThIDE window.

## The Source Control panel

Open it with **View → Source Control**, **Git → Source Control**, from the command palette
(*Show Source Control*), or by clicking the branch in the status bar. It shows:

- the branch, ↑ahead ↓behind, and the repository's folder, with **Sync** and a **⋯** menu (Commit…,
  Fetch, Pull, Push, Publish Branch, Add Remote…, Open Repository Folder);
- what is running ("Fetching…"), with git's progress and **Cancel**;
- a line about the last operation (*Synced.*, *Sign-in canceled.*);
- while a merge is stopped on conflicts, the **Conflicts** group: each file in conflict with its
  actions, then **Finish Merge** and **Abort Merge** (see [Conflicts](#conflicts));
- a note when a rebase or cherry-pick started elsewhere is still in progress (finish or abort it in
  a terminal);
- the changed files, in up to two groups:
  - **Changes in project**: files inside the folder you opened;
  - **Other changes in this repository**: when the repository holds more than your project (one
    repository for a whole karst area, say), changes outside the opened folder are listed here.

Each row has **Open**, **Compare with Last Commit** and, for a file the last commit has,
**Discard Changes**. Double-click a row to compare it (or to open it, for a new file). The refresh
button at the top reads the status again.

When the opened folder is not in a repository, the panel offers **Put Project under Git…** and
**Clone…**.

## Sync

**Sync** (in the panel, or **Git → Sync**) does the whole round in fixed steps:

1. **Save.** Editors with unsaved changes are listed; the choice is Save or Cancel, because
   anything left unsaved would be missing from the commit.
2. **Commit.** If anything in the opened folder changed, the commit sheet opens (below).
3. **Fetch** what the others pushed and, if there is any, **merge** it into your branch.
4. **Push** your commits. If someone pushed in the meantime, ThIDE fetches and merges once more and
   pushes again.

Your work is committed before git touches any file, so whatever happens next, your version stays
in the history.

Sync is greyed out, and its tooltip says why, while there is no upstream branch (use **Publish
Branch**), no commit yet, a detached HEAD, or a merge that is not finished (resolve and finish it, or
abort it: see [Conflicts](#conflicts)).

### The commit sheet

The changed files of the opened folder, all ticked. Untick a file to leave it out of this commit.
The message is filled in from the file list ("Update entrance.th; add north.th"); change it to say
what you did. Files over 50 MB are marked: hosting services warn at 50 MB and refuse files over
100 MB, so think twice before committing a big scan.

When the repository holds more than your project, only the opened folder is offered; changes
elsewhere stay as they are.

### When the merge cannot go ahead

- **Files in the way.** The incoming changes touch a file you changed but did not commit (one you
  unticked, say). Git does not overwrite it, so nothing is merged. ThIDE names the files and offers
  to commit them and carry on.
- **Conflicts.** You and someone else changed the same lines of a file. Your work is committed and
  safe. ThIDE lists the files and offers **Resolve** or **Abort Merge**, which goes back to your
  last commit. **Resolve** opens the Merge Conflicts view: see [Conflicts](#conflicts).

After a merge, the files git changed are reloaded in their editors and the project is indexed
again.

### When the project's automation changed

If a pull brings changes to the project's `.thide` hooks, tasks or macros (they run commands on
your computer), a trusted folder stops being trusted. ThIDE shows the changes and asks whether to
trust it again; until you do, nothing the project defines runs.

## Conflicts

A conflict means that you and someone else changed the same lines of a file, and git cannot tell
which version is right. Different people working on different survey files rarely meet; conflicts
come from shared index files (the lists of `input` lines) and from two people redrawing the same
`.th2` scrap. Sync often, and fetch when you open the project (on by default), and you will see
"↓ behind" before you start editing.

Sync commits your work before it merges, so nothing you choose here can lose it: your own version
stays in the history whatever you keep.

### The Merge Conflicts view

It opens by itself when a Sync stops on conflicts and you choose **Resolve**, and when you open a
project that is still in the middle of a merge (from an earlier session, or one started in a
terminal). You can also open it with **Git → Merge Conflicts**, or from the **Conflicts** group of
the Source Control panel, which offers the same actions.

Each file in conflict is listed with what each side did (*Both changed*, *Deleted by them*,
*Deleted by you* …) and how many conflict blocks are left in it. For each file:

- **Keep Mine**: your version of the whole file, as in your last commit.
- **Take Theirs**: the incoming version of the whole file.
- **Open and Edit**: open the file and combine the two versions by hand (below).
- **Compare**: your version, the common ancestor and theirs side by side, with the lines each side
  changed highlighted. Read-only.
- **Mark Resolved**: the file is as it should be now. An open editor is saved first. While the file
  still has conflict markers, ThIDE asks before marking it, because the markers would be committed.

Keep Mine and Take Theirs replace the file on disk. If its editor has unsaved edits, ThIDE asks
first. Either way the file is marked resolved.

When one side deleted the file, the choice is spelt out: *Keep the File* or *Accept Deletion* when
they deleted it, *Accept Deletion* or *Restore the File* when you did.

A binary file, such as a scan or a photo, cannot be combined line by line: it offers only Keep
Mine and Take Theirs.

When no file is left in conflict, **Finish Merge** commits the merge. Then **Sync** sends it to the
remote. **Abort Merge** at any point goes back to your last commit, as if the Sync had not merged.

### Conflict blocks in the editor

Git writes both versions into a conflicted text file, between marker lines:

```
<<<<<<< HEAD
    1 2 5.50 90 0
=======
    1 2 5.70 90 0
>>>>>>> origin/main
```

The lines after `<<<<<<<` are yours, the lines after `=======` are theirs. With git's `diff3`
conflict style there is a third part, after `|||||||`: the common ancestor.

In the editor each block is tinted (yours green, theirs blue, the ancestor orange, the marker lines
grey), and the `<<<<<<<` line carries four actions:

- **Keep Mine** and **Take Theirs**: this block only;
- **Keep Both**: your lines, then theirs (for two `input` lines that should both stay, say);
- **Compare**: the three versions of the whole file, side by side.

Each is one step of **Edit → Undo**. You can also edit the block by hand: delete the marker lines
and keep what is right. Then save, and **Mark Resolved**.

### Leftover markers

A Therion file with a marker line (one that starts at the beginning of the line with `<<<<<<<`,
`|||||||`, `=======` or `>>>>>>>`) gets an error in the Diagnostics panel: *Unresolved merge
conflict*. **Compile** refuses to start while any file of the project has one and names the file and
line, instead of letting Therion stop with a message that does not say what is wrong.

## Commit, Fetch, Pull and Push on their own

The **⋯** menu and the **Git** menu also have the single steps:

- **Commit…**: save, then the commit sheet; nothing leaves your computer.
- **Fetch**: see what the others pushed (↓ in the status bar) without changing your files.
- **Pull**: fetch and merge. Your uncommitted changes are not committed first; a merge that would
  overwrite them stops and names them.
- **Push**: send your commits. If the remote has commits you do not have yet, it says so: Pull or
  Sync first.
- **Publish Branch**: push a branch that has no upstream yet, and make the remote's branch its
  upstream.

## Signing in

ThIDE stores no passwords or tokens. Git's own credential helpers remember them: Git Credential
Manager (part of Git for Windows, it offers a browser sign-in for GitHub, GitLab and Bitbucket),
the macOS keychain, or libsecret on Linux. SSH keys and the SSH agent work as they do in a
terminal.

When git or ssh needs to ask something (a user name, a token, a key passphrase, or "unknown host
key, continue?"), ThIDE shows the question word for word. A password or passphrase is masked (tick
*Show what I type* to see it). Cancel stops the operation cleanly with *Sign-in canceled*. For an
unknown host key, compare the fingerprint with the one your club or hosting service publishes
before you answer **Yes**.

The small program that carries these questions from git to ThIDE, `thide-askpass`, is installed
next to ThIDE.

## Clone a project

**File → Clone Repository…**, **Git → Clone…** or *Clone a Repository…* on the Welcome page:

1. Give the address (`https://…`, `git@host:club/cave.git`) or pick a folder (**Folder…**) such as
   a USB stick or a share.
2. Choose where to put it and the folder name.
3. **Clone**. ThIDE opens the new folder. Git is allowed there; the project's `.thide` automation
   still asks for trust, as for any folder.

Plain `http://` addresses get a warning: passwords travel unencrypted. Addresses that would make
git run a command (`ext::…`) are refused.

## Put a project under git

**Git → Put Project under Git…** (or the button in the Source Control panel) turns the opened
folder into a repository:

1. ThIDE shows the `.gitignore` and `.gitattributes` it will write. You can edit both; nothing is
   written before you confirm.
   - The `.gitignore` lists what this project's thconfigs actually export (`export … -o …`), plus
     `therion.log` and ThIDE's scratch configs. It is not a list of extensions, since a `.pdf` or a
     `.png` can be an output in one project and a scan in another.
   - The `.gitattributes` keeps line endings the same on every computer for the Therion text files
     and marks scans and maps as binary. Large-file storage (LFS) is not set up.
2. `git init`, the two files, then the commit sheet for the first commit.
3. ThIDE offers **Add Remote…**.

## Add a remote and publish

**Git → Add Remote…** asks for a name (`origin` by default) and an address: a hosting service, a
club server, or a folder such as a bare repository on a USB stick. ThIDE then offers to publish the
current branch there.

### Is the remote public?

Cave locations are sensitive, and a public repository publishes the entrance coordinates. Before
the first push to a remote, ThIDE checks whether anyone can read it without signing in. For an SSH
address on GitHub, GitLab, Bitbucket, Codeberg or Gitea, it checks the https address of the same
repository. If the remote is readable, ThIDE warns you once for that remote and asks whether to
push anyway. The check is best effort: a remote it cannot tell about is checked again next time.
Turn it off, or have every remote checked again, in **Settings → Git**.

## Settings → Git

- **Git program**: the full path of git, if ThIDE does not find it (the same setting as in
  External Tools).
- **Name and email for commits**, saved in your global git configuration. When they are missing,
  ThIDE asks before the first commit, with an *Only for this project* box.
- **Fetch when a project is opened** (on by default): shows "↓ behind" before you start editing,
  which avoids most conflicts. It never asks for a sign-in; if one is needed, the panel says so.
- **Check whether anyone can read a remote** before the first push (on by default).
- **Folders where git may run**, each with **Remove**.

## Discard changes

**Discard Changes** on a row puts a file back as it is in the last commit, after asking. It is
offered only for files the last commit has (modified or deleted); a new file is never deleted.

## Compare with last commit

**Compare with Last Commit** puts the file as it was in the last commit next to the file as it is
now, side by side, with the changed lines highlighted. If the file is open, the right side is the
editor's text, unsaved edits included. Older Therion files are often not UTF-8; the last-commit
version is read with the same encoding detection the editor uses, so accented names come out right.

It is in the Explorer's right-click menu, on each row of the Source Control panel, in the editor
tab's right-click menu, and in the command palette for the active file. It is offered for files
that the last commit has: modified, renamed, deleted or in conflict.

## When something is not shown

- *Nothing git-related at all*: the folder is not inside a git repository.
- *git not found*: install git, or give its path in **Settings → External Tools**.
- *git too old*: update git to 2.25 or later.
- *git error*: git refused, and the panel shows its message word for word. A common one on a shared
  or copied drive is *detected dubious ownership*; git's message says which `git config` command
  makes the folder safe.
- *offline*: the remote could not be reached. Check the network (or that the USB stick is plugged
  in) and Sync again.
- *Fetch on open needs a sign-in*: the remote asks for a password or passphrase, which the fetch on
  open never does. Press **Fetch** or **Sync** to sign in.
- *Permission denied (publickey)*: the SSH key is not accepted. Check that your public key is added
  to your account on the server, and that the key is loaded in your SSH agent.
