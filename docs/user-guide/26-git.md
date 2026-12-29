# 26. Projects kept in git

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

Click it to open the branch menu: switch to another branch, make a new one, see all branches, or
open the Source Control panel (see [Branches](#branches)). Before git is allowed, or outside a
repository, a click opens the Source Control panel. Hover over it for the details.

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

When you open a project that is in a git repository, the panel is added on the left, beside the
Explorer, without taking the focus. It is added once per project: if you close it, it stays closed
until you open another project. A project that is not in a repository does not get it, unless you
opened it yourself. You can always open it with **View → Source Control**, **Git → Source Control**,
from the command palette (*Show Source Control*), or by clicking the branch in the status bar. It
shows:

- the branch, ↑ahead ↓behind, and the repository's folder, with **Sync** and a **⋯** menu (Commit…,
  Fetch, Pull, Push, Publish Branch, Put Work Aside…, Work Put Aside…, Undo Last Commit…, Amend Last
  Commit…, Revert a Commit…, New Tag…, Tags…, Add Remote…, Open Repository Folder);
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
**Discard Changes**. Double-click a row to compare it (or to open it, for a new file). Right-click a
row for **Add to .gitignore** (see [Files git should not keep](#files-git-should-not-keep)). The
refresh button at the top reads the status again.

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

The message is suggested from what the ticked files change in the survey data: "Add survey Lower
passage (12 shots, 64.3 m), team Ana Pop, Dan Vasile, 2026-02-14", "Extend survey entrance (+3 shots,
+18.2 m)", or "Update 3 surveys" with one line per survey below it (shots added, removed or
corrected, splays, stations moved, fixed points, equates). When the ticked files change no survey
data (only drawings, notes or settings), the message names the files instead ("Update
entrance.th; add north.th"). The line under the message says which it is. The suggestion follows
your ticks until you type in the message; after that it stays yours. Messages are written in the
language of the interface by default; if everyone in your club reads the repository in one language,
choose English or Romanian in **Settings → Git**.

Files over 50 MB are marked (change the size in **Settings → Git**): hosting services
warn at 50 MB and refuse files over 100 MB, so think twice before committing a big scan. When the
repository uses Git LFS, the warning reminds you to check that such files match an LFS rule in
`.gitattributes`. Setting up LFS is left to you (`git lfs track`); ThIDE does not do it.

When the repository holds more than your project, only the opened folder is offered; changes
elsewhere stay as they are.

### The check before a commit

The sheet checks the files you are about to commit, the way the Diagnostics panel does (syntax,
references between files, loops, blunders, stations used but never surveyed …), and lists the
errors and warnings it finds in the ticked files, with file and line. Unticking a file takes its
findings off the list. **Go to** beside a finding closes the sheet and opens its file at that line
in the editor, so you can put it right; a message you wrote is kept, and the next commit sheet starts
with it. Errors in files that are not part of this commit are only counted.
The check also warns about files the project uses (through `source`, `input` or `load`, from the
active thconfig) that git would still not have after this commit: a new file you did not tick, or
one `.gitignore` leaves out. Teammates who pull would be missing it. **Go to** opens the line that
pulls it in. With errors the button reads **Commit anyway**: a broken survey can still be committed, but you see it
first. When **Also run a Therion compile** is on in **Settings → Git**, Therion compiles the
project too, in a folder of its own (nothing is written into the project), and its errors are added;
this takes longer, so it is off by default.

### When the merge cannot go ahead

- **Files in the way.** The incoming changes touch a file you changed but did not commit (one you
  unticked, say). Git does not overwrite it, so nothing is merged. ThIDE names the files and offers
  to commit them and carry on, or to **put your work aside** and carry on: your uncommitted changes
  are set aside, the merge runs, and ThIDE then offers to bring them back (see
  [Put work aside](#put-work-aside)).
- **Conflicts.** You and someone else changed the same lines of a file. Your work is committed and
  safe. ThIDE lists the files and offers **Resolve** or **Abort Merge**, which goes back to your
  last commit. **Resolve** opens the Merge Conflicts view: see [Conflicts](#conflicts).

After a merge, the files git changed are reloaded in their editors and the project is indexed
again.

### When the project's automation changed

If a pull brings changes to the project's `.thide` hooks, tasks or macros (they run commands on
your computer), a trusted folder stops being trusted. ThIDE shows the changes and asks whether to
trust it again; until you do, nothing the project defines runs.

### Hooks after a sync

A hook for the *SyncFinished* event (see [Script hooks](20-extensibility.md#script-hooks)) runs when a
**Sync**, **Pull** or **Push** has ended — after its questions are answered, whether it worked or not.
It is told which operation it was, whether it succeeded, how it ended, and the commit before and after
(`THIDE_GIT_FROM`, `THIDE_GIT_TO`; `${gitFrom}`, `${gitTo}`), so it can, say, rebuild only when
commits came in. Fetch, Commit and the other steps run none. The project's own *SyncFinished* hooks
run only in a trusted folder, like every other project hook; and when the pull itself changed them and
you did not trust the folder again, they are left out without a second question.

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
- **Combine Additions** (survey and configuration files): keep what both sides added, when that is all they did
  (below).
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

### Survey files where both sides only added

Most conflicts in survey files are two cavers adding to the same place: each added an `input` line
to the index file, or shots to the end of the same centreline. Nothing is really in conflict, both
additions should stay. **Combine Additions** does that for a `.th` file and for a `.thconfig` (or a
file named `thconfig`):

- `input` lines, and `source` lines in a thconfig: yours, then theirs, none twice (a bare `source`
  that opens an inline block is not combined);
- shot rows appended to the same centreline: yours, then theirs; a row both sides added is kept
  once;
- `equate` lines: yours, then theirs, none twice.

It compares each block with the common ancestor and combines only when both sides **only added**
lines there. A changed or deleted line, shot rows next to other commands (a new `data` line, a
`flags` line), rows added under different `data` lines, or `newline`-style data leave the file as it
is, and a message says why and at which line. The combined file is checked before it is written:
if it would have an error or a warning that neither side had, it stays in conflict. When every
block combines, the file is marked resolved.

The same thing runs by itself after a Sync's merge stops on conflicts (**Settings → Git → After a
merge stops on conflicts, combine survey files where both sides only added lines**, on by default).
A notice names the files it combined. When no conflict is left, Sync finishes the merge and pushes
as if there had been none; otherwise the Merge Conflicts view lists what is left for you.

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
- **Combine Additions** (survey and configuration files): this block only, as described above, so a row both sides
  added is not written twice;
- **Compare**: the three versions of the whole file, side by side.

Each is one step of **Edit → Undo**. You can also edit the block by hand: delete the marker lines
and keep what is right. Then save, and **Mark Resolved**.

### Leftover markers

A Therion file with a marker line (one that starts at the beginning of the line with `<<<<<<<`,
`|||||||`, `=======` or `>>>>>>>`) gets an error in the Diagnostics panel: *Unresolved merge
conflict*. **Compile** refuses to start while any file of the project has one and names the file and
line, instead of letting Therion stop with a message that does not say what is wrong.

## Put work aside

**Git → Put Work Aside…** (also in the panel's ⋯ menu) sets every uncommitted change in the
repository aside, new files included, and puts the files back as they are in the last commit. Give
it a name you will recognize; a name with the date is suggested. Editors with unsaved changes are
saved first, so they go aside too. Nothing leaves your computer. (Git calls this a *stash*.)

**Git → Work Put Aside…** lists what is aside, newest first:

- **Bring back** puts the changes back into your files and removes them from the list;
- **Bring back a copy** does the same but keeps them in the list;
- **Delete** throws them away, after asking.

If files changed since the work was put aside, on the same lines, bringing it back leaves them in
conflict. The Merge Conflicts view opens: *mine* is the current version, *theirs* the one put aside.
Resolve each file there; there is nothing to finish afterwards. The work also stays in the list
until you delete it.

## Undo or amend the last commit

**Undo Last Commit…** takes the last commit back and keeps its changes in your files, ready to commit
again. **Amend Last Commit…** opens the commit sheet with the last commit's message: change the
message, tick changed files to add them to the commit, and choose **Amend**.

Both are offered only while the commit is your own: ThIDE refuses once any remote branch has the
commit (it was pushed, so teammates may have it), for a merge commit, for the repository's first
commit (undo only), and on a detached HEAD. Changing a pushed commit would rewrite history others
already have; make a new commit, or revert, instead.

## Revert a commit

**Git → Revert a Commit…** opens [History](#history); select the commit and press **Revert**. ThIDE
makes a new commit that undoes that commit's changes. History is kept, so this is the safe way to
take back something that was already pushed. Merge commits cannot be reverted this way.

If files have uncommitted changes, ThIDE offers to put them aside first and to bring them back once
the revert is done. If later commits changed the same lines, the revert stops on conflicts: resolve
them in the Merge Conflicts view as for a merge, then **Finish Revert**, or **Abort Revert** to leave
everything as it was. If, once resolved, nothing is left to change, the revert ends without a
commit.

## Tags

A tag names a moment in the project's history for good: a survey season, the version of a map that
was printed. **Git → New Tag…** tags the last commit with a name and a description (an annotated
tag). **Git → Tags…** lists the tags, newest first, with:

- **New…**;
- **Open read-only**: opens the project as it was at that tag, in a read-only copy (below);
- **Compile as it was**: compiles the project as it was at that tag and compares it with today's (see
  [The project as it was](#the-project-as-it-was));
- **Push** sends the selected tag to the remote, and **Push all** sends every tag; both go to the
  remote of your upstream branch, after the same checks as a push (see
  [Coordinates in a push](#coordinates-in-a-push));
- **Delete** deletes the tag on this computer, after asking. A copy already pushed stays on the
  remote; ThIDE does not delete tags there.

**Open read-only** writes the files as they were at the tag into a folder of ThIDE's own in the
temporary folder, marks them read-only, and opens it in place of your project. A notice offers
**Back to my project**. The copy has no git history and is not a working copy: changes made there
are not kept. It is deleted when you leave it (or, if ThIDE was closed first, at a later start).

## Work in files: an expedition without a network

At camp there is often no network and no server, but several laptops. Git can still carry the work
between them in a file (a *git bundle*) on a USB stick or sent by any other means. No remote is
needed on either side.

**Git → Export New Work to a File…** writes the commits of the current branch that the other laptop
lacks. It asks what that laptop already has:

- **Everything up to the last file exchanged**: the usual choice once the laptops have swapped a
  file; ThIDE remembers, for each branch, how far the last file sent and the last file received
  went (and forgets it when the branch is deleted);
- **What the remote already has**: when both laptops last synced with the same server before
  leaving;
- **Everything up to a tag or commit**, for example the tag set before the expedition;
- **Nothing yet: write the whole history**: always works, and makes a bigger file.

Then it suggests a file name made of the project, the branch, the date and the time, and says how
many commits it wrote. When the other laptop already has everything, it writes nothing and says so.

**Git → Import Work from a File…** on the other laptop checks the file with git first, then brings
its commits in and merges them exactly as [Sync](#sync) does: the same conflicts flow, the same
reload of open files and of the index, and the same question when the project's automation changed.
Nothing is pushed. If the file starts from commits this laptop does not have (it was exported from a
point too far ahead), nothing is changed and the message lists the missing commits: export again
from an earlier point, or with the whole history. A file that was not copied completely is refused
the same way.

Both commands are also in the ⋯ menu of the Source Control panel and in the command palette. Back
home, a normal **Sync** with the server carries everything on.

## Received files kept as they arrived

When you import a TopoDroid, Survex, Compass or GPX file that is inside the project (from the
incoming folder, or with an Import command), ThIDE first commits the received file alone and
unchanged, with a message such as "Raw import: day3.th (TopoDroid)", and then makes the import's own
edits, which are left for your commit. The original data thus stays in the history even after the
survey files are edited. It is skipped, with a notice, when other changes are already staged
(`git add`), when `.gitignore` leaves the file out, or while a merge is not finished; the import goes
on in every case. The option is on by default and belongs to the project (**Settings → Git**).

git can only keep files that are inside the project's repository. By default a file imported from
elsewhere on the disk stays where it is and is not committed. If you turn on **This project: first
copy a file imported from outside the project into the incoming folder** (**Settings → Git**, saved
in the project's `.thide/project.json`), ThIDE puts a copy in the incoming folder and commits that
copy as it arrived. A file of the same name with the same contents is reused; a different one is
kept, and the copy gets a name such as `day3-2.th`.

## Maps compiled on the server

Most git hostings can run a job on every push (CI). **Settings → Git → Compile the maps on the server
on every push** (off by default) writes a workflow file that installs Therion, compiles each
thconfig of the project and keeps the maps and models it exports as results you can download from
the hosting's page for that run:

1. Turn the option on and pick the **Hosting**: Forgejo (`.forgejo/workflows/thide-maps.yml`), Gitea
   (`.gitea/workflows/thide-maps.yml`), GitHub (`.github/workflows/thide-maps.yml`) or GitLab
   (`.gitlab-ci.yml`).
2. Pick where Therion comes from: the Debian/Ubuntu `therion` package (the default), or a container
   image that already has Therion; for Forgejo, Gitea and GitHub the image also needs Node.js, on a
   Debian or Ubuntu base, for the checkout step.
3. **Preview and write…** shows the file before anything is written. ThIDE never overwrites a file it
   did not write: if `.gitlab-ci.yml` already exists, for example, add the compile to it by hand.
4. Commit and push the file like any other change. The compiling starts on the server with that
   push.

On Forgejo and Gitea, Actions must be enabled for the repository and a runner must be available;
the runner label (`runs-on`) may need changing for your server. Turning the option off offers to
remove the files ThIDE wrote; commit the removal to stop the compiling on the server.

## Files git should not keep

Right-click a file or folder in the Explorer, or a row in the Source Control panel, and choose
**Add to .gitignore**:

- **This file** or **This folder**;
- **All \*.ext files**: every file with the same extension, anywhere.

The line goes into the `.gitignore` of the project folder (or of the repository, for files outside
the project). If git already tracks matching files, `.gitignore` alone does not change that: ThIDE
lists them and offers to stop tracking them (`git rm --cached`). They stay on your computer, but the
next commit removes them from the repository, and teammates' copies are deleted when they next
Sync. Keep a copy elsewhere if they need the files.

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

ThIDE stores no passwords, tokens or passphrases. Git's own credential helpers remember them: Git
Credential Manager (part of Git for Windows, it offers a browser sign-in for GitHub, GitLab and
Bitbucket), the macOS keychain, or libsecret on Linux. SSH keys and the SSH agent work as they do in
a terminal.

When a server asks for a user name and password (or an access token), ThIDE shows one **Sign in**
window with both fields. Within one operation it is asked only once: a **Sync** runs a fetch and a
push (and, when the push was overtaken, another fetch and push), each a git command of its own, and
they all reuse what you typed. Without a credential helper git forgets a sign-in as soon as each
command ends, so before this every Sync asked twice, and each time for the user name and then the
password. If the sign-in is refused, the next operation asks again.

On Windows with Git Credential Manager installed (the Git for Windows default), an HTTPS sign-in
shows Git Credential Manager's own window instead of ThIDE's, often a sign-in in your browser. That
is expected: Git Credential Manager then remembers the sign-in, and the next operations do not ask.

Between operations a sign-in is remembered only by a credential helper:

- When git has one, the Sign in window names it and says where it keeps sign-ins.
- When git has none, the window offers **Remember it with** the safe helper this computer has (Git
  Credential Manager, the Windows Credential Manager, the macOS keychain, libsecret, or else git's
  memory for 48 hours after the last use, which writes nothing to disk), for every project or for
  this project only. Nothing changes unless you tick it: then ThIDE sets `credential.helper` in git's configuration and hands the sign-in to that
  helper after it worked. The plain-text `store` helper is never offered. On a computer that several
people use under one account (a club or camp laptop), do not tick it with git's memory: for 48 hours
anyone at that computer could push as you.

The **?** button in the Sign in window and in **Settings → Git → Sign-in** says which helpers git
uses, where each keeps sign-ins (for example Control Panel → Credential Manager → Windows Credentials,
Keychain Access, Passwords and Keys), how to remove one, and where your SSH keys are (`~/.ssh`).

When git or ssh needs to ask something else (a key passphrase, or "unknown host key, continue?"),
ThIDE shows the question word for word, with the same **?** help. A password or passphrase is masked
(tick *Show what I type* to see it). Cancel stops the operation cleanly with *Sign-in canceled*. For
an unknown host key, compare the fingerprint with the one your club or hosting service publishes
before you answer **Yes**. A key passphrase is asked once per operation too; to type it once per
session, add the key to the SSH agent (`ssh-add`).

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

### Coordinates in a push

Before every push to a remote anyone can read, ThIDE looks at what the push would publish there for
the first time: fixed points in a real coordinate system (a `fix` with any `cs` but local), and the
entrances whose position they give. If there are any, it lists them and asks: **Push anyway** or
**Cancel**. Entrances that no fixed point locates are listed only under *Entrances without
coordinates*, as they give no position. Coordinates the remote already has are not listed again.

Tick **Never push this project's coordinates to a public remote** to make it the project's rule.
The rule is kept in the project's `.thide/project.json`, so it travels with the project and the
whole club follows it: from then on such a push stops, with a note saying why. Turn the rule on or
off in **Settings → Git** (*This project: never push coordinates to a public remote*). The rule is
checked even when the public-remote check is off.

Pushing tags is checked the same way: a tag on a commit the remote does not have yet can publish
coordinates too. A tag on a commit the remote already has adds nothing and is not listed.

When the project has the rule on and ThIDE **could not tell whether the remote is public or
private** (the server may want a sign-in before it answers, or it could not be reached), it still
lists what the push would publish, and says plainly that it could not tell. Push only if you know
the remote is private (**Push, it is private**); tick *This remote is private: do not ask again for
it* so it is not asked again (**Check them all again** in **Settings → Git** forgets that). Without
the rule, such a remote is pushed to as before.

## Settings → Git

- **Git program**: the full path of git, if ThIDE does not find it (the same setting as in
  External Tools).
- **Name and email for commits**, saved in your global git configuration. When they are missing,
  ThIDE asks before the first commit, with an *Only for this project* box.
- **Fetch when a project is opened** (on by default): shows "↓ behind" before you start editing,
  which avoids most conflicts. It never asks for a sign-in; if one is needed, the panel says so.
- **Check for teammates' commits in the background** (off by default), every so many minutes. It
  fetches quietly, like the fetch on open: it never asks for a sign-in (the status bar says when one
  is needed) and changes none of your files. When new commits came in, a notice says how many, with
  a **Sync** button. Each batch is announced once.
- **Check whether anyone can read a remote** before the first push (on by default).
- **Warn about files over** N MB in the commit sheet (50 MB by default).
- **Language of suggested commit messages**: Same as the interface (default), English, or Romanian.
- **Also run a Therion compile in the check before a commit** (off by default).
- **A station counts as moved beyond** N m (0.05 m by default), for the *What changed* report.
  Positions are worked out without loop closure, so a very small value can list stations in loops
  that did not really move.
- **After a merge stops on conflicts, combine survey files where both sides only added lines** (on
  by default): see [Survey files where both sides only added](#survey-files-where-both-sides-only-added).
- **Draw removed legs too (dashed) when new passages are highlighted** (on by default): see
  [New passages in the 3D Viewer and the Mainline Preview](#new-passages-in-the-3d-viewer-and-the-mainline-preview).
- **This project: commit received survey files as they arrived, before importing them** (on by
  default): see [Received files kept as they arrived](#received-files-kept-as-they-arrived); it is
  written to the project's `.thide/project.json`.
- **Maps compiled on the server** (off by default): see
  [Maps compiled on the server](#maps-compiled-on-the-server).
- **This project: never push coordinates to a public remote**: the project's rule (see
  [Coordinates in a push](#coordinates-in-a-push)); it is written to the project's
  `.thide/project.json`.
- **Sign-in**: the credential helpers git uses and where each keeps sign-ins (**?** explains how to
  remove one). When there is none, **Set up** sets the safe helper this computer has, for every
  project or this project only. A plain-text `store` helper is pointed out. **Forget the sign-in**
  asks every helper to forget the sign-in for a server address (`git credential reject`); the open
  project's remote is filled in.
- **Compare program**, for *Open in external compare*: see
  [Open in an external compare program](#open-in-an-external-compare-program).
- **SSH key**: see below.
- **Folders where git may run**, each with **Remove**.

### SSH keys

With an SSH key, git signs in to GitHub, GitLab or Forgejo without a password. **Settings → Git →
SSH key** helps make one and put it in place:

1. **Key file**: `~/.ssh/id_ed25519` is suggested, the file ssh tries without any configuration.
   ThIDE never writes over an existing key file; choose another name to make a second key.
2. **Passphrase**, twice. It protects the key file if someone copies it. ThIDE runs `ssh-keygen`
   (by its full path) and hands it the passphrase through ThIDE's own sign-in helper, the way ssh
   asks for a key's passphrase (`SSH_ASKPASS`). The passphrase is never on a command line, where
   other programs could read it, and is not stored. If this `ssh-keygen` does not take it that
   way, the key is deleted again and you are told to make it in a terminal. A key without a
   passphrase is made only after you confirm.
3. **Create key** makes an ed25519 key. The **public key** is shown, with **Copy**. It is safe to
   share.
4. Open your hosting service's SSH key page (GitHub, GitLab, Codeberg, or enter your Forgejo or
   Gitea server's address and **Open its key page**), choose *Add key* (or *New SSH key*), paste
   and save.
5. **Test connection**: enter a host such as `github.com` (the user is `git` unless you write
   `user@host`, and `host:port` sets a port) and ThIDE runs `ssh -T`. A passphrase, or a question
   about a host key ssh has not seen before, is asked in a dialog. The server's greeting (which
   names your account) is shown when it works.

## Discard changes

**Discard Changes** on a row puts a file back as it is in the last commit, after asking. It is
offered only for files the last commit has (modified or deleted); a new file is never deleted.

## Compare with last commit

**Compare with Last Commit** opens the diff editor: the file as it was in the last commit on the
left, the file as it is now on the right. If the file is open, the right side is the editor's text,
unsaved edits included. Older Therion files are often not UTF-8; the last-commit version is read
with the same encoding detection the editor uses, so accented names come out right.

It is in the Explorer's right-click menu, on each row of the Source Control panel, in the editor
tab's right-click menu, and in the command palette for the active file. It is offered for files
that the last commit has: modified, renamed, deleted or in conflict.

### The diff editor

The two sides stay level with each other: where one side has lines the other has not, the other
side shows a hatched gap, so the lines that match are always side by side. Three kinds of change
have three colours, chosen to stay apart with red-green or blue-yellow colour blindness, in the
light, dark and high-contrast themes:

- an **added** line (only the right side has it): bluish green, **+** beside the line number;
- a **removed** line (only the left side has it): orange, **−**;
- an **edited** line (its old text on the left, its new text on the right): purple, **~**. Inside
  it, the words that were removed are marked orange and struck through on the left, the words that
  were added green and underlined on the right.

The current change has a solid blue mark beside its line numbers. In the inline view an edited
line's old and new text are purple too, with − and + beside them.

- **▼ / ▲** (or **F7** / **Shift+F7**) move to the next or previous change; the toolbar says which
  one you are on, for example *Change 2 of 5*.
- **Inline** shows one column instead of two: the removed lines above the lines that replace them,
  with the line numbers of both sides.
- The two sides scroll together.
- When the right side is the file in your project (Compare with Last Commit), you can edit it right
  there: the edits go into the file's own editor tab, which opens in the background if it was not
  open, so they are undone, marked unsaved and saved the normal way. **Save** (or **Ctrl+S**) saves
  the file. Edits made in the editor tab show up in the diff editor too.
- If only the line endings differ (Windows and Linux line endings), the diff editor says so instead
  of marking every line.

The diff editor is a window of its own, so you can keep it open next to the main window. History's
diffs and the comparison offered when a file changed on disk use it too (those are read-only).

### Open in an external compare program

**Open in external compare** opens the same two versions in a compare program of your own. It is
in the diff editor's toolbar, on each row of the Source Control panel, and on each file of a commit
in History.

Choose the program in **Settings → Git → Compare program**, or with **Compare program…** in the diff
editor's toolbar, which opens that setting. The first time the diff editor opens on a computer that has
other compare programs, a bar at its top names them once, with the same button.

- **The first one found** (default): TortoiseGitMerge, TortoiseMerge, WinMerge, Beyond Compare,
  Meld, KDiff3 or Visual Studio Code, looked for in their usual install folders and on the PATH.
- One of the programs found, by name (its path is shown).
- **Git's diff tool**, when `diff.tool` is set in your git configuration: ThIDE runs `git difftool`.
- **Command line**: your own, for example `meld {left} {right}`. `{left}` and `{right}` are the two
  files, `{leftTitle}` and `{rightTitle}` their names. The program is started directly, not through
  a shell, so names with spaces are safe.

A version from a commit is written to a private temporary folder, read-only, and deleted when you close
the compare program. If ThIDE closes first, the files stay for as long as the program is open, and a
later start of ThIDE removes them after it was closed. Some programs hand a new comparison to a window
of theirs that is already open and end at once; their files are removed by a later start too. The file in your project is passed
as it is. A program is never taken from the project folder, so a file in a received project cannot
pose as your compare program.

## Change markers in the editor

In a repository, the editor marks the lines that differ from the last commit, in a thin strip just
left of the text:

| Marker | Meaning |
|---|---|
| green bar | lines added |
| blue bar | lines changed |
| red wedge | lines deleted at this place |

The markers follow your typing (a moment after you stop) and are computed in the background, so
large files stay responsive. Click a marker to see the lines as they were in the last commit, with
**Revert this change** to put them back. The revert is one edit in the editor: **Ctrl+Z** undoes it.

From the keyboard, **F7** and **Shift+F7** move to the next or previous change and show it there, with
**Revert this change** focused: **Enter** reverts, **Escape** closes. The editor's context menu (the
Menu key, or **Shift+F10**) has **Show Change on This Line** and **Revert this change** for the line
with the cursor.

## Blame

**Git → Blame (who changed each line)**, the editor tab's right-click menu, or the command palette
turns blame on for a file: a column left of the line numbers shows, for each group of lines, the
commit that last changed them, its date and its author. Hover over it for the commit message; click
it to see that commit in [History](#history). Lines you changed and have not committed show *Not
committed yet*; this works with unsaved edits too. The same command turns blame off again. From the
keyboard, **Show Commit of This Line** in the editor's context menu, or in the command palette, shows
the commit of the line with the cursor; the menu item names the commit, its date and its author.

## History

**Git → History** opens the History view (at the bottom, by default) with the commits of the
repository, newest first. **File History** shows only the commits that changed one file or folder:
right-click the file or folder in the Explorer, right-click an editor tab, or use **Git → File
History** for the active file. A file's history follows it across renames. **Whole repository**
goes back to all commits. More commits are read as you scroll down.

Select a commit to see its full message, its author and date, and the files it changed. Double-click
a file (or right-click it → **Show changes**) to open that file's diff for the commit in the diff
editor. In a file's history, double-clicking a commit shows the file's diff directly.

For the selected commit:

- **Revert**: make a new commit that undoes it (see [Revert a commit](#revert-a-commit)). Offered for
  commits of the current branch.
- **Tag…**: name this commit with a tag (see [Tags](#tags)).
- **New branch…**: start a branch at this commit (see [Branches](#branches)).
- **Copy hash**: put the commit's full id on the clipboard.
- **What changed since this commit**: the survey report from this commit to the branch's last
  commit. Ctrl+click a second commit and the button becomes **What changed between these commits**
  (see [What changed](#what-changed)).
- **Compile as It Was Here**: compile the project as it was at this commit and compare it with today's
  (see [The project as it was](#the-project-as-it-was)).

A merge's files are compared with its first parent.

### The graph

At the left of the list each commit is a sign on a line, and the line leads down to the commit it
builds on. As long as everybody worked one after the other this is a single line. Where two people
worked at the same time, or on separate branches, the lines part, and they come together again at the
merge.

- Each column has its own colour and its own sign (circle, square, diamond, triangle), a **merge** is
  hollow, and the commit your files are at has a ring around it.
- The labels name the **branches** and **tags** at a commit: a fork for a branch on this computer, a
  cloud for a branch on the remote, a tag for a tag. The current branch is marked with ●.
- **↑** marks a commit that is on no remote yet (not pushed), **↓** one that the remote branch has and
  your branch has not received yet (not pulled).
- Rest the pointer on a row to read the same in words. Screen readers read it with the row.

**Current branch** shows what the current branch contains and what waits for it on the remote; choose
**All branches** to see every branch and tag. The current branch keeps the leftmost column. ThIDE
remembers the choice for each project.

The list beside it sets the order: **By branch** keeps the commits of one line of work together, **By
date** lists the newest first, whatever branch they are on. Either way, no commit comes above one that
builds on it.

### Filter the history

**Filter** opens three boxes: a **file or folder** (a path in the project), an **author** (part of the
name or e-mail address) and **text in the message**. A commit is shown when it meets all the boxes you
filled in. Capitals and diacritics do not matter: *stefan* finds *Ștefan*. The line below says how many
commits are shown.

With a filter on, a solid line still means "builds directly on". A **dashed line** passes over commits
that the filter leaves out. **Clear** empties the boxes, and closing **Filter** takes the filters off.

## What changed

The **What Changed** view (at the bottom, by default; also **Git → What Changed**) tells what a
range of commits did to the survey data:

- the totals: surveys new, changed and removed; shots added, removed and corrected, with their
  length; the net length; stations added and moved;
- one row per survey, with its team and survey dates;
- one row per team member: the shots and length they added (from the `team` lines of the
  centrelines the new shots are in), and in which surveys;
- one row per commit (the latest 50; the totals cover the whole range), merges left out;
- fixed points added, changed or removed, the files touched, and files that could not be read.

After a Sync or Pull that brought in teammates' work, a notice offers **See what changed**; the
**Last sync** button in the view shows that report again. From History, choose **What changed
since this commit**, or select two commits and choose **What changed between these commits**.

What the last sync brought in is kept per project, so **Last sync** and **New passages** still have
it after ThIDE restarts. It is this computer's own record, in `.thide/git-last-sync.json`, kept out
of git through the repository's `.git/info/exclude`, so it is never committed. When its commits are
no longer in the repository's history (the history was rewritten on the server, or the project was
cloned again), ThIDE forgets it until the next sync.

Lengths count as Therion counts them: splays, duplicate and surface shots are left out. A shot
written the other way round is the same shot. A *moved* station is one whose position, worked out
shot by shot from a station both versions share, changed by more than the tolerance in **Settings →
Git**.

**Export Markdown…** saves the report as a Markdown file (to paste into club notes or a forum post);
**Export CSV…** saves the tables for a spreadsheet (numbers with a dot).

### New passages in the 3D Viewer and the Mainline Preview

The legs the report shows as added are drawn again over the 3D model and the Mainline Preview,
thicker, in the green of added lines (bluish green, which reads for colour-blind eyes too), over a
dark or light halo; removed legs are dashed, in the orange of removed lines. The **New passages**
button on both toolbars switches this on and off for both, and a legend says how many legs and
metres are new. With no report shown, switching it on uses what the last Sync or Pull brought in.

On a survey row or a team member row of the report, **Show in 3D** opens the 3D Viewer and frames
those legs. The 3D Viewer shows the model last compiled: when some legs are not in it, the status
line says how many and asks you to compile the project again. A leg is drawn while both of its
stations are on the screen. The Mainline Preview draws a removed leg only where both of its stations
are still in the sketch.

## The project as it was

ThIDE can compile an older version of the project with Therion and set its lengths and maps beside
today's. Start from one of these:

- **Compile as It Was Here** for a commit selected in [History](#history);
- **Compile as it was** for a tag in **Git → Tags…**;
- **Git → Compile the Project as It Was…**, also in the command palette: choose a tag or a recent
  commit, or type a commit, a tag or a branch.

When the old version has several thconfigs, ThIDE asks which one to compile and proposes the active
one if it existed then. Therion runs in the background, in a temporary folder. Your files, your
last compile and the open project stay as they are, and you can go on working and compiling. The
**As It Was** view (at the bottom, by default) shows the progress, with **Cancel**, and then:

- the length, surveys, shots and stations then and today, with the difference. Two lengths are
  shown: the one ThIDE calculates, and the one Therion reports in its log. Today's Therion length
  comes from your last compile, and is marked when that compile is older than today's files.
  Therion takes its length from Survex, so without Survex installed only ThIDE's is shown;
- the maps and models of the old version, each with a button that opens it and, when today's project
  has the same file, a button that opens today's. ThIDE says when today's is older than today's
  survey files: compile the project first to compare like with like;
- what changed from then to today, one row per survey, as in [What changed](#what-changed);
- notes on anything handled differently from an ordinary compile;
- the **Log** tab, with what Therion wrote.

Today's numbers are read from the files as they are saved. Without Therion on this computer the
numbers are still shown, without maps.

**Commands of the old version.** Hooks, tasks and macros never run. When the old files hold `system`
lines, or its `therion.ini` names programs to run, ThIDE lists them and asks: **Compile Without Them**
(the usual choice), **Run Them** or **Cancel**. It does not ask when you trust the project and today's
version runs the same commands, with the scripts they name unchanged; a note then says that they ran.
Commands that run have your rights and can change files outside the temporary folder.

**Outputs that point elsewhere.** An old thconfig may write to an absolute path, to `../` or through a
symbolic link. Those files are written in the temporary folder instead, and a note says so. If ThIDE
cannot make sure of that, it does not compile.

**Missing files.** Git may not have everything the old version needs: files that were ignored or never
added, files outside the repository, files kept with Git LFS and not downloaded, submodules. ThIDE
names each one, with the file and line that ask for it, and does not start Therion when a file it needs
is missing; **Compile Anyway** starts it all the same. A missing scan or sketch is only noted. A file
outside the repository that exists on this computer is read as it is today, and noted.

The temporary folder is deleted with **Remove**, when you compile another old version, open another
project or close ThIDE (or, if ThIDE stopped unexpectedly, at a later start).

## Branches

A branch is a separate line of work, for example one expedition's survey, kept apart from the rest
until it is merged. **Git → Branches…** lists the branches on this computer and those on the remote
(the current one is marked with ●), with what each follows, whether it is already merged, and its
last commit. From there:

- **Switch to** makes the branch current: the project's files change to that branch's version. A
  branch that is only on the remote gets a local branch of the same name that follows it.
- **New…** (also **Git → New Branch…**, or **New branch…** in History) starts a branch at the last
  commit or at the commit chosen in History; it asks for a name and whether to switch to it now.
- **Delete** removes a branch of this computer that is already merged, after asking. A branch with
  commits not merged anywhere is kept, and ThIDE says why.

The status bar's branch is the quickest way: click it for a menu of branches to switch to.

ThIDE never carries work over to another branch silently. If any editor has unsaved edits, or files
have uncommitted changes, it lists them and offers **Put work aside and switch**: the open files are
saved, all uncommitted changes are put aside (see [Put work aside](#put-work-aside)), and the switch
goes ahead. Afterwards ThIDE offers to bring the work back on the new branch; if you say no, it stays
in **Work Put Aside** for later. Without putting it aside, nothing changes.

After a switch, open files reload, the project is reindexed, and, as after a pull, if the project is
trusted and its `.thide` hooks, tasks or macros differ on the new branch, ThIDE asks for trust again
(see [When the project's automation changed](#when-the-projects-automation-changed)).

## The Git log

**Git → Git Log** opens a panel at the bottom that lists every git command ThIDE ran: the time, the
operation it was part of (Sync, Commit, Switch branch, Put work aside, New tag, Revert a commit, Import
bundle, Combine additions…), the command line, the exit code and how long it took. A command that
belongs to no operation is named by git's own command, as in *Other (git config)*. **▸** on a row shows the folder it ran in and what git wrote (its messages, and the start of
its output). Passwords, tokens and the askpass keys are replaced by `***` before anything is kept,
including a password written into a remote's address.

- **Operation** shows the commands of one operation; **Only failed** the ones that did not work.
- **Background runs**: the status and history refreshes ThIDE runs by itself are hidden unless you
  tick it (a failed one always shows).
- **Copy** copies the selected rows (or all that are shown), with git's output; **Copy all** every
  row shown; **Clear** empties the log.

The log keeps the last 500 commands, in memory only. When asking for help with a git problem, a copy
of the failed command from here says exactly what git did.

To keep a longer record, tick **Write every git command ThIDE runs to a file** under **Git log file**
in **Settings → Git** (off by default). Each command is added at the end of the file in the same form
as **Copy**, with the same `***` in place of passwords and tokens; a successful background run is
written without its output. ThIDE never shortens or deletes the file, so delete it yourself when it
gets large. Leave the path empty for `logs/git.log` in ThIDE's settings folder, or choose another file
with **Browse…**. If the file cannot be written (a missing drive, no permission), ThIDE says so once
and git goes on as usual.

## The assistant and git

The AI assistant (see [Extensibility](20-extensibility.md#ai-assistants-mcp)) can read the project's git
state with two tools that change nothing: `vcs_status` gives the branch, its upstream, how far ahead or
behind it is (as of the last fetch: the tool fetches nothing) and the changed files of the project
folder; `vcs_diff` gives the changes against the last commit (files as saved on disk), between two
commits, branches or tags, or for one file, with a summary of what changed in the survey data before
the diff text. They run git only in a folder where you chose **Allow git here**, never write (not even
git's index) and see only the project folder, even when the repository is larger. The separate
`therion-mcp` server, which other AI programs start, accepts the same answer for exactly that folder, for
these two tools and nothing else. What the assistant
may send to the model applies to their answers as to any other: see the data choices in
[Extensibility](20-extensibility.md#ai-assistants-mcp).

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
- *Something failed and the message is short*: **Git → Git Log** shows the command, its exit code and
  everything git wrote.
