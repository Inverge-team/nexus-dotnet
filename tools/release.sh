#!/usr/bin/env bash
# Prepare a release on dev — the one place the version is bumped (every package shares it):
#
#   tools/release.sh rc        # 1.0.0-rc.13 → 1.0.0-rc.14 (next release candidate)
#   tools/release.sh final     # 1.0.0-rc.14 → 1.0.0        (drop the rc suffix)
#   tools/release.sh patch     # 1.0.0 → 1.0.1   (minor / major likewise)
#   tools/release.sh 1.1.0-rc.1
#
# Sets VersionPrefix/VersionSuffix in Directory.Build.props and renames
# CHANGELOG.md's `## [Unreleased]` to `## [<version>] — <today>`. Then commit,
# push dev and merge dev → main: release.yml tests and publishes it.
# Refuses without release notes under `## [Unreleased]`.
set -euo pipefail
cd "$(dirname "$0")/.."
die() { echo "$1" >&2; exit 1; }
[ $# -eq 1 ] || die "Usage: tools/release.sh rc|final|patch|minor|major|<version>"
PREFIX=$(sed -n 's:.*<VersionPrefix>\(.*\)</VersionPrefix>.*:\1:p' Directory.Build.props | head -1)
SUFFIX=$(sed -n 's:.*<VersionSuffix>\(.*\)</VersionSuffix>.*:\1:p' Directory.Build.props | head -1)
CURRENT="$PREFIX${SUFFIX:+-$SUFFIX}"
IFS=. read -r MA MI PA <<< "$PREFIX"
case "$1" in
  rc) [[ "$SUFFIX" =~ ^rc\.([0-9]+)$ ]] || die "Not a release candidate ($CURRENT) — use patch/minor/major or an exact version."
      NP="$PREFIX"; NS="rc.$((BASH_REMATCH[1] + 1))" ;;
  final) [ -n "$SUFFIX" ] || die "$CURRENT has no suffix to drop."; NP="$PREFIX"; NS="" ;;
  patch) NP="$MA.$MI.$((PA + 1))"; NS="" ;;
  minor) NP="$MA.$((MI + 1)).0"; NS="" ;;
  major) NP="$((MA + 1)).0.0"; NS="" ;;
  *) [[ "$1" =~ ^([0-9]+\.[0-9]+\.[0-9]+)(-(.+))?$ ]] || die "Unknown bump \"$1\"."; NP="${BASH_REMATCH[1]}"; NS="${BASH_REMATCH[3]}" ;;
esac
NEXT="$NP${NS:+-$NS}"
[ "$NEXT" != "$CURRENT" ] || die "Already $NEXT."
grep -qE '^## \[Unreleased\][[:space:]]*$' CHANGELOG.md || die 'CHANGELOG.md has no "## [Unreleased]" section. Write the release notes under one at the top first.'
grep -qF "## [$NEXT]" CHANGELOG.md && die "CHANGELOG.md already has a \"## [$NEXT]\" section."
python3 - "$NP" "$NS" "$NEXT" <<'PY'
import datetime, re, sys
np_, ns, nxt = sys.argv[1:4]
p = 'Directory.Build.props'
s = open(p, encoding='utf-8').read()
s = re.sub(r'<VersionPrefix>[^<]*</VersionPrefix>', '<VersionPrefix>%s</VersionPrefix>' % np_, s, count=1)
s = re.sub(r'<VersionSuffix>[^<]*</VersionSuffix>', '<VersionSuffix>%s</VersionSuffix>' % ns, s, count=1)
open(p, 'w', encoding='utf-8').write(s)
c = open('CHANGELOG.md', encoding='utf-8').read()
c = re.sub(r'^## \[Unreleased\]\s*$', '## [%s] — %s' % (nxt, datetime.date.today().isoformat()), c, count=1, flags=re.M)
open('CHANGELOG.md', 'w', encoding='utf-8').write(c)
PY
echo "$CURRENT → $NEXT (Directory.Build.props, CHANGELOG.md)."
echo "Next: commit, push dev, merge dev → main — release.yml tests and publishes it."
