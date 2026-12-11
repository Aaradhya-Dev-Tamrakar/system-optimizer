#!/usr/bin/env bash
# Decides what .github/workflows/release.yml publishes from the checked-out commit, as key=value lines.
# A version tag gives a Stable release. Anything else gives a nightly: the last Stable version plus the commits since it.
# The .csproj version is not used for nightlies: after a version bump they would outrank the Stable release they lead up to.
set -euo pipefail

tag=""
if [ "${GITHUB_REF_TYPE:-branch}" = tag ]; then tag=$GITHUB_REF_NAME; fi

stable_tags=$(git tag --merged HEAD | grep -E '^v[0-9]+\.[0-9]+\.[0-9]+$' | sort -V)
base=$(grep -vxF -- "$tag" <<< "$stable_tags" | tail -n 1)

if [ -n "$tag" ]; then
  version=${tag#v}
  project=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' WinGovernor.csproj)
  if [ "$version" != "$project" ]; then
    echo "::error::Tag $tag does not match version $project in WinGovernor.csproj." >&2
    exit 1
  fi
  if ! git merge-base --is-ancestor HEAD origin/main; then
    echo "::error::Tag $tag is not on main." >&2
    exit 1
  fi
  publish=true nightly=false
else
  commits=$(git rev-list --count "$base..HEAD")
  version=${base#v}.$commits
  publish=true nightly=true
  if [ "$commits" = 0 ] || git rev-parse -q --verify "refs/tags/v$version" > /dev/null; then publish=false; fi
fi

printf '%s\n' "version=$version" "base=$base" "nightly=$nightly" "publish=$publish"
