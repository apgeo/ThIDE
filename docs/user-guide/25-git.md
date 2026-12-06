# 25. Projects kept in git

> [← Back to the User Guide home](README.md) · [ThIDE project home](../../README.md)

Many clubs keep a cave project in a [git](https://git-scm.com) repository, so that everyone's
surveys end up in one place with a full history. When the folder you open is inside a git
repository, ThIDE shows which branch you are on, which files you changed since the last commit, and
what exactly changed in each.

This version **only shows**. It does not commit, pull or push: do that with git in a terminal or
with another git program, and ThIDE picks the result up within a moment.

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

Open it with **View → Source Control**, from the command palette (*Show Source Control*), or by
clicking the branch in the status bar. It shows:

- the branch, ↑ahead ↓behind, and the repository's folder;
- a note when a merge or rebase started elsewhere is still in progress (finish or abort it in a
  terminal);
- the changed files, in up to three groups:
  - **Conflicts**;
  - **Changes in project**: files inside the folder you opened;
  - **Other changes in this repository**: when the repository holds more than your project (one
    repository for a whole karst area, say), changes outside the opened folder are listed here.

Each row has **Open** and **Compare with Last Commit**. Double-click a row to compare it (or to
open it, for a new file). The refresh button at the top reads the status again.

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
