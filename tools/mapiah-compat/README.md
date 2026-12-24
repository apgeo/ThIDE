# Mapiah compatibility check

ThIDE offers a Mapiah update only when the version is listed as `tested` in
[`compat/mapiah-compat.json`](../../compat/README.md). Mapiah releases often, so a scheduled workflow,
[`.github/workflows/mapiah-compat.yml`](../../.github/workflows/mapiah-compat.yml), checks each new release
the same way it used to be checked by hand and proposes the list update as a pull request. The owner
approves by merging it and rejects by closing it.

| File | What it is |
|---|---|
| `mapiah_compat.py` | The whole check, in Python 3 (standard library only). Runs in the workflow and locally. |
| `dart/thide_compat_roundtrip_test.dart` | A Flutter test copied into a temporary Mapiah checkout: Mapiah reads and rewrites every input file. |
| `th2probe/` | A small .NET 10 program on ThIDE's own libraries: reads originals and rewrites with ThIDE's parser; writes ThIDE's new-scrap files. Not in `ThIDE.sln`, so the solution build and CI never compile it. |

## What it does

1. **Plan.** Reads the Mapiah releases from the GitHub API (published, not drafts or pre-releases, tags
   `vX.Y.Z`). The *candidate* is the newest release that is newer than every version on the list, whatever
   its status. When several are new, only the newest is checked; the others are named in the pull request.
   The *baseline* is the newest version on the list marked `tested` that is older than the candidate.
   Nothing happens when there is no new release, or when a pull request for the candidate was closed
   before (a rejection is remembered through its branch name, `compat/mapiah-<version>`).
2. **Prepare.** Clones Mapiah (blob-less) with a worktree at each tag, builds the probe, and collects the
   inputs, the same for both versions: every `.th2` tracked in Mapiah at the candidate's tag (its test and
   showcase files, including deliberately invalid ones), every `.th2` tracked in ThIDE, and the two files
   ThIDE creates for a new scrap.
3. **Round trip**, for the baseline and the candidate, each with the Flutter version Mapiah's own Linux
   release workflow pins at that tag (`flutter-version:` in `.github/workflows/linux.yml`): Mapiah's
   `TH2FileParser` reads each input and `TH2FileWriter` writes it back with Save's options. Then the probe
   reads each original and each rewrite with ThIDE's reader and `Th2Parser` and records, per file, the
   element counts (scraps, points, lines, areas, line vertices) and the warning and error codes the rewrite
   has and the original does not.
4. **Launch**, for both versions. Downloads the Linux AppImage, checks its SHA-256 against the release
   asset's `digest`, unpacks it with `--appimage-extract` (no FUSE needed) and starts
   `squashfs-root/AppRun` under `xvfb-run` from a folder named `folder with space`, passing the relative
   name of a ThIDE new-scrap file, as ThIDE starts Mapiah, with a throw-away `HOME`. A launch passes when
   the process is still running after 20 s and its output has no error line about the file. Mapiah prints
   nothing when it cannot open a file, so the check also looks at its recent files list (its shared
   preferences in that `HOME`): from 1.4.0 it holds the file's absolute path, which shows Mapiah resolved
   the relative name and opened the file. The candidate must do that whenever the baseline does (1.3.0
   and older never do). Then the launched process group is killed, nothing else.
5. **Report.** The verdict compares the two versions **per file**, not the absolute numbers, because the
   absolute numbers are not zero: Mapiah refuses its own invalid fixtures, its clean-up drops degenerate
   lines and areas (element counts change), and a few rewrites of invalid fixtures get new warnings. For
   each file the check compares (did Mapiah read it, the rewrite's counts, the new codes). All files equal
   and the launch passed: **passed**. Anything else, including a round trip or launch that could not run
   for the candidate: **needs a look**, with the differing files listed (names, counts and codes only).
   Whether the rewritten bytes changed between versions is shown for information and does not count.
6. **Propose.** Builds the new `compat/mapiah-compat.json` (newest first, `testedOn`, a `notes` line with
   the numbers, `sha256` of the AppImage, Windows `.exe` and macOS `.dmg` from the release's asset digests,
   `updated`), checks it the way ThIDE reads it, commits it to `compat/mapiah-<version>` as
   `github-actions[bot]` and opens a pull request against `main`:
   - **passed:** a normal pull request, entry `"status": "tested"`. Merging it is the approval.
   - **needs a look:** a **draft** pull request whose entry says `"status": "untested"`. ThIDE treats an
     `untested` entry exactly like an unlisted version, so merging it by mistake changes nothing for users,
     and the check does not propose that version again. To approve after a look, change the status to
     `tested` on the branch, mark the pull request ready and merge.

   On later runs an open pull request for the same version is updated (body, draft state, and the branch
   only when the proposed file changed); never duplicated. If anyone else pushed to the branch, the check
   leaves the branch and the pull request alone. A run with the same result pushes nothing.

Nothing from the contents of a `.th2` file reaches the report or the pull request: only file names,
counts and diagnostic codes. The inputs are public test files.

## Running it locally

Needs Python 3.10+, git, the .NET 10 SDK, Flutter (the version Mapiah pins, on `PATH` or with
`--flutter`), `xvfb-run` for the launch check (or `--no-xvfb` to use `$DISPLAY`). Set `GH_TOKEN` to avoid
the GitHub API's anonymous rate limit (read-only calls). Use a work folder outside the repository.

```bash
# Everything, report only: check 1.4.0 against the newest tested version older than it.
python3 tools/mapiah-compat/mapiah_compat.py run --work /tmp/mapiah-compat --version 1.4.0 --dry-run

# What the scheduled run would do now (newest unlisted release, if any), still without a pull request.
python3 tools/mapiah-compat/mapiah_compat.py run --work /tmp/mapiah-compat --repo apgeo/ThIDE --dry-run

# Step by step, as the workflow runs it:
python3 tools/mapiah-compat/mapiah_compat.py plan --work W [--version X.Y.Z]
python3 tools/mapiah-compat/mapiah_compat.py prepare --work W
python3 tools/mapiah-compat/mapiah_compat.py roundtrip --work W --which baseline [--flutter PATH]
python3 tools/mapiah-compat/mapiah_compat.py roundtrip --work W --which candidate [--flutter PATH]
python3 tools/mapiah-compat/mapiah_compat.py launch --work W
python3 tools/mapiah-compat/mapiah_compat.py report --work W
python3 tools/mapiah-compat/mapiah_compat.py propose --work W --dry-run
```

The work folder then holds `verdict.json`, `pr-body.md`, `pr-title.txt`, the would-be
`mapiah-compat.json`, the per-file results of each side (`mapiah-<version>.jsonl` from Mapiah,
`thide-<version>.json` from the probe) and `launch-<version>/mapiah-output.log`.

A version given with `--version` (the workflow's `version` input) is checked even if it is listed; when it
is listed, the run is report-only, so a test run can never turn a tested entry into an untested one.

## The workflow

Runs weekly (Mondays, 05:17 UTC) and on demand (*Actions → Mapiah compatibility check → Run workflow*, with `version` and
`dry_run`). A run with nothing new ends after the plan step, in seconds; a full check takes about
10–15 minutes. Every run writes its report to the run summary and keeps the results as an artifact for
30 days.

Repository settings it needs:

- **Settings → Actions → General → Workflow permissions: "Allow GitHub Actions to create and approve pull
  requests"** must be on (and allowed by the organization), otherwise `gh pr create` with the workflow's
  token fails with "GitHub Actions is not permitted to create or approve pull requests". The workflow
  itself asks for `contents: write` and `pull-requests: write`.

Optional:

- Secret **`MAPIAH_COMPAT_TOKEN`**: a fine-grained personal access token (or GitHub App token) with
  *Contents* and *Pull requests* read/write on this repository. Events caused by the default
  `GITHUB_TOKEN` do not start other workflows, so without it **CI does not run on these pull requests**
  (they change only `compat/mapiah-compat.json`; to run CI anyway, close and reopen the pull request or
  run CI by hand). With the secret set, the branch is pushed and the pull request opened with that token,
  and CI runs as usual.
- Variable **`MAPIAH_COMPAT_NOTIFY`**: GitHub logins (space-separated) mentioned at the end of the pull
  request, so they get a notification even if they do not watch the repository.

GitHub disables scheduled workflows in a public repository after 60 days without activity in it; it says
so by email and the workflow can be re-enabled on the Actions page.
