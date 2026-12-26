#!/usr/bin/env bash
# Opens an issue when Therion's newest release is not in compat/therion-compat.json and has no issue yet.
# Used by .github/workflows/therion-release.yml. To see what it would do, without opening anything:
#   DRY_RUN=1 GITHUB_REPOSITORY=apgeo/ThIDE tools/therion-release/new-release-issue.sh
set -euo pipefail
cd "$(dirname "$0")/../.."

tag="$(gh api repos/therion/therion/releases/latest --jq .tag_name)"
if [[ ! "$tag" =~ ^v([0-9]+\.[0-9]+\.[0-9]+)$ ]]; then
  echo "Therion's newest release has the tag '$tag', not a version; nothing to do."
  exit 0
fi
version="${BASH_REMATCH[1]}"

if jq -e --arg v "$version" 'any(.versions[]; .version == $v)' compat/therion-compat.json > /dev/null; then
  echo "Therion $version is already in the list."
  exit 0
fi

title="Therion $version is out"
# Closed issues count too: closing one means it was dealt with.
known="$(gh issue list --repo "$GITHUB_REPOSITORY" --state all --search "\"$title\" in:title" --json title \
  | jq --arg t "$title" 'any(.[]; .title == $t)')"
if [[ "$known" == true ]]; then
  echo "There is already an issue '$title'."
  exit 0
fi

body="[Therion $version](https://github.com/therion/therion/releases/tag/$tag) is not in \`compat/therion-compat.json\`, so ThIDE offers it only as not tested yet.

- [ ] Read its changes, and teach ThIDE new commands, options and log lines
- [ ] Compile the test projects with it and compare
- [ ] On Windows, update to it from ThIDE and roll back
- [ ] Add it to \`compat/therion-compat.json\`

The steps are described in \`compat/README.md\`, section Therion."

if [[ -n "${DRY_RUN:-}" ]]; then
  printf 'Would open:\n%s\n\n%s\n' "$title" "$body"
else
  gh issue create --repo "$GITHUB_REPOSITORY" --title "$title" --body "$body"
fi
