# Compatibility lists

- [`mapiah-compat.json`](#mapiah): which Mapiah releases have been checked with ThIDE.
- [`therion-compat.json`](#therion): the same for Therion.

ThIDE downloads both from the `main` branch when it checks for updates, so a change here reaches every
ThIDE install without a ThIDE release.

## Mapiah

`mapiah-compat.json` tells ThIDE which [Mapiah](https://github.com/rsevero/mapiah) releases have been
checked with it. ThIDE downloads it from the `main` branch on GitHub
(`https://raw.githubusercontent.com/apgeo/ThIDE/main/compat/mapiah-compat.json`) when it checks for
Mapiah updates. Changing it here changes what every ThIDE install offers, without a ThIDE release.

| Field | Meaning |
|---|---|
| `minimumVersion` | Older Mapiah versions are reported as too old. |
| `versions[].status` | `tested`: offered to users who keep "Only offer versions tested with ThIDE" on (the default). `blocked`: never offered, with `notes` saying why. `untested`, or not listed at all: *untested*. |
| `versions[].sha256` | SHA-256 of each release file, by its exact name. ThIDE installs a file only when its hash matches this one, or, for files not listed here, GitHub's own `digest` for the asset. |

### How a new version gets onto this list

A daily workflow (`.github/workflows/mapiah-compat.yml`, scripts and details in
[`tools/mapiah-compat/`](../tools/mapiah-compat/README.md)) notices a Mapiah release newer than every
version listed here. It reads and rewrites a few hundred `.th2` files with that release and with the newest
version already marked `tested`, compares how ThIDE's parser sees the results of the two, and starts the
Linux AppImage the way ThIDE does. Then it opens a pull request from `compat/mapiah-<version>` that adds the
version here. When everything matches, the entry says `tested`: **merge** to approve, and every ThIDE offers
it at its next check. When something differs, the pull request is a draft and the entry says `untested`, so
merging it unchanged offers nothing new; its description lists the differences. **Close** the pull request
to reject the version: it is not proposed again.

### Approving a new Mapiah release by hand

1. Check it with ThIDE (the round-trip and launch check described in the Mapiah integration notes).
2. Add an entry with `"status": "tested"`, the date, a short note and the three files' hashes, taken
   from the GitHub API (`GET /repos/rsevero/mapiah/releases/tags/vX.Y.Z`, field `digest`) and checked
   against a download.
3. Merge to `main`. ThIDE installs pick it up at their next check (at most once a day, or with
   *Check now*).

To try a list before it is merged, start ThIDE with `THIDE_MAPIAH_COMPAT_URL` set to its raw URL
(https only), e.g. the file on a branch.

To withdraw a version, set `"status": "blocked"` and explain why in `notes`.

## Therion

`therion-compat.json` has the same fields. A weekly workflow
(`.github/workflows/therion-release.yml`) opens an issue when Therion's newest release is not listed
here. The check itself is done by hand, because a new release can bring syntax that ThIDE's parser has
to learn first. To approve a Therion release:

1. Read its `CHANGES`. If it adds or changes commands, options or log lines, teach ThIDE those first
   (`TherionVersion.json`, `TherionSyntaxVersion.Default`).
2. Compile test projects with it and compare ThIDE's reading of them with Therion's log.
3. On Windows, let ThIDE update an older Therion to it, and roll back.
4. Add an entry with `"status": "tested"`, the date, a short note and the hash of
   `therion-setup-vX.Y.Z.exe`: the `digest` of the asset in
   `GET /repos/therion/therion/releases/tags/vX.Y.Z`, checked against a download.
5. Merge to `main`.

The hash matters on Windows only; elsewhere the entry decides what ThIDE announces as tested. To try a
list before it is merged, set `THIDE_THERION_COMPAT_URL` to its raw URL (https only).
