#!/usr/bin/env bash
# Releases a version: checks the repository, shows what goes into the release and pushes the tag vX.Y.Z.
# Everything else is done by .github/workflows/release.yml: release notes from the commits, the zip, the GitHub
# Release, manifest.json and the version in build.yaml.
#
# Usage: ./scripts/release.sh X.Y.Z [--yes]
set -euo pipefail

VERSION="${1:-}"
YES="${2:-}"
[[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Usage: ./scripts/release.sh X.Y.Z [--yes]" >&2; exit 2; }
TAG="v$VERSION"
cd "$(git rev-parse --show-toplevel)"

fail() { echo "Not released: $1" >&2; exit 1; }

[ "$(git rev-parse --abbrev-ref HEAD)" = "main" ] || fail "switch to main first."
[ -z "$(git status --porcelain)" ] || fail "commit or stash your changes first."
git fetch --quiet --tags origin main
[ "$(git rev-parse HEAD)" = "$(git rev-parse origin/main)" ] || fail "main and origin/main differ: push or pull first."
# Read first, then searched: in a pipe, grep -q may stop before git has finished writing, and pipefail would hide the match.
MESSAGE="$(git log -1 --pretty=%B)"
if grep -qiE '\[(skip ci|ci skip|no ci|skip actions|actions skip)\]|^skip-checks: *true' <<< "$MESSAGE"; then
  fail "the last commit's message contains a skip marker such as [skip ci]: GitHub would not run the release. Add a commit without it."
fi
if git rev-parse -q --verify "refs/tags/$TAG" > /dev/null; then fail "tag $TAG already exists (a version is never reused)."; fi

PREVIOUS="$(git tag --list 'v[0-9]*.[0-9]*.[0-9]*' --sort=-v:refname | head -n 1)"
if [ -n "$PREVIOUS" ]; then
  HIGHEST="$(printf '%s\n%s\n' "${PREVIOUS#v}" "$VERSION" | sort -V | tail -n 1)"
  [ "$HIGHEST" = "$VERSION" ] || fail "$VERSION is not higher than the last release ${PREVIOUS#v}."
fi

echo "Release $TAG from $(git rev-parse --short HEAD) on main. Commits since ${PREVIOUS:-fork-base}:"
git log --no-merges --pretty='  %s' "${PREVIOUS:-fork-base}..HEAD"
echo
echo "What the release notes will say (the workflow sorts these under Added and Fixed):"
NOTES="$(bash ./scripts/plain-notes.sh "${PREVIOUS:-fork-base}" HEAD)"
echo "${NOTES:-- No user-facing changes.}" | sed 's/^/  /'
echo
if [ "$YES" != "--yes" ]; then
  read -r -p "Push tag $TAG and start the release? [y/N] " answer
  [ "$answer" = "y" ] || [ "$answer" = "Y" ] || fail "cancelled."
fi

git tag -a "$TAG" -m "Release $TAG"
git push origin "$TAG"
echo "Tag pushed. Follow the run: https://github.com/snskArora/streaming_recommendation_plugin/actions/workflows/release.yml"
echo "When it is done, 'git pull' brings the bot's commit (manifest.json and the version in build.yaml)."
