#!/usr/bin/env bash
# Would this publish what it changes? Used by release.yml (on main) and
# release-check.yml (on pull requests into main), so a merge can never again
# finish green without publishing the code it carries. Tag-independent (this
# repo's tags stop at rc.3): it compares against main, or against nuget.org.
#
#   tools/release_check.sh <ref> --base <base>   # a pull request: <ref> merging into <base>
#   tools/release_check.sh <ref>                 # main after a merge
#
# Fails when package code (src/, Directory.*.props) changed but the version
# (Directory.Build.props VersionPrefix/VersionSuffix) did not — compared with the
# base branch, or, on main, when this version is already on nuget.org and the
# code changed after the commit that set it — and when a new version has no
# `## [<version>]` CHANGELOG section (or `## [Unreleased]` is still on top).
# `result=release|nothing` goes to $GITHUB_OUTPUT. Needs full history.
set -euo pipefail
REF="${1:-HEAD}"
BASE=""
[ "${2:-}" = "--base" ] && BASE="${3:-}"
cd "$(dirname "$0")/.."

out() { echo "$1=$2"; [ -n "${GITHUB_OUTPUT:-}" ] && echo "$1=$2" >> "$GITHUB_OUTPUT"; return 0; }
fail() { echo "::error::$1"; exit 1; }
PATHS=(src Directory.Build.props Directory.Packages.props)
FIX="On dev run: tools/release.sh rc|patch|minor|major — it bumps the version and dates CHANGELOG's [Unreleased] section — then merge again."

version_at() {
  local props prefix suffix
  props=$(git show "$1:Directory.Build.props")
  prefix=$(echo "$props" | sed -n 's:.*<VersionPrefix>\(.*\)</VersionPrefix>.*:\1:p' | head -1)
  suffix=$(echo "$props" | sed -n 's:.*<VersionSuffix>\(.*\)</VersionSuffix>.*:\1:p' | head -1)
  [ -n "$prefix" ] || fail "No VersionPrefix in Directory.Build.props at $1."
  if [ -n "$suffix" ]; then echo "$prefix-$suffix"; else echo "$prefix"; fi
}

changelog_ready() {
  local first
  first=$(git show "$REF:CHANGELOG.md" | grep -m1 -E '^## ' || true)
  case "$first" in "## [Unreleased]"*) fail "CHANGELOG.md still starts with '## [Unreleased]'. Run tools/release.sh — it renames it to '## [$VERSION] — <date>'." ;; esac
  git show "$REF:CHANGELOG.md" | grep -qF "## [$VERSION]" || fail "CHANGELOG.md has no '## [$VERSION]' section for the new version."
}

VERSION=$(version_at "$REF")
out version "$VERSION"

if [ -n "$BASE" ]; then
  BASE_VERSION=$(version_at "$BASE")
  CHANGED=$(git diff --name-only "$(git merge-base "$BASE" "$REF")" "$REF" -- "${PATHS[@]}" || true)
  if [ "$BASE_VERSION" = "$VERSION" ]; then
    if [ -n "$CHANGED" ]; then
      echo "Package files changed:"; echo "$CHANGED" | sed 's/^/  /' | head -30
      fail "The package changed, but the version is still $VERSION (the same as the base), so merging would publish nothing. $FIX"
    fi
    echo "::notice::No package changes — nothing to publish."; out result nothing; exit 0
  fi
  changelog_ready; echo "::notice::Ready to release $VERSION."; out result release; exit 0
fi

LOWER=$(echo "$VERSION" | tr '[:upper:]' '[:lower:]')
if curl -fsSL "https://api.nuget.org/v3-flatcontainer/inverge.nexus/index.json" 2>/dev/null | grep -q "\"$LOWER\""; then
  BUMP=$(git log -1 --format=%H -G '<Version(Prefix|Suffix)>' "$REF" -- Directory.Build.props)
  CHANGED=$(git diff --name-only "$BUMP" "$REF" -- "${PATHS[@]}" || true)
  if [ -n "$CHANGED" ]; then
    echo "Package files changed since $VERSION was set ($BUMP):"; echo "$CHANGED" | sed 's/^/  /' | head -30
    fail "$VERSION is already on nuget.org, but the package changed since, so nothing would be published. $FIX"
  fi
  echo "::notice::$VERSION is already published and nothing changed since — nothing to publish."; out result nothing; exit 0
fi
changelog_ready; echo "::notice::Ready to release $VERSION."; out result release
