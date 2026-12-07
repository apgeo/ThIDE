# Mapiah compatibility list

`mapiah-compat.json` tells ThIDE which [Mapiah](https://github.com/rsevero/mapiah) releases have been
checked with it. ThIDE downloads it from the `main` branch on GitHub
(`https://raw.githubusercontent.com/apgeo/ThIDE/main/compat/mapiah-compat.json`) when it checks for
Mapiah updates. Changing it here changes what every ThIDE install offers, without a ThIDE release.

| Field | Meaning |
|---|---|
| `minimumVersion` | Older Mapiah versions are reported as too old. |
| `versions[].status` | `tested`: offered to users who keep "Only offer versions tested with ThIDE" on (the default). `blocked`: never offered, with `notes` saying why. Anything not listed is *untested*. |
| `versions[].sha256` | SHA-256 of each release file, by its exact name. ThIDE installs a file only when its hash matches this one, or, for files not listed here, GitHub's own `digest` for the asset. |

## Approving a new Mapiah release

1. Check it with ThIDE (the round-trip and launch check described in the Mapiah integration notes).
2. Add an entry with `"status": "tested"`, the date, a short note and the three files' hashes, taken
   from the GitHub API (`GET /repos/rsevero/mapiah/releases/tags/vX.Y.Z`, field `digest`) and checked
   against a download.
3. Merge to `main`. ThIDE installs pick it up at their next check (at most once a day, or with
   *Check now*).

To try a list before it is merged, start ThIDE with `THIDE_MAPIAH_COMPAT_URL` set to its raw URL
(https only), e.g. the file on a branch.

To withdraw a version, set `"status": "blocked"` and explain why in `notes`.
