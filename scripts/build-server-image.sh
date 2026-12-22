#!/bin/sh
# Builds the server image and prints its versioned tag.
set -eu

cd "$(dirname "$0")/.."
revision=$(git rev-parse HEAD)
version="$(sed 's/-.*//' VERSION)-dev.$(printf '%.12s' "$revision")"
if [ -n "$(git status --porcelain)" ]; then
    version="$version.dirty"
fi

docker build --build-arg "SKILLHOLD_BUILD_VERSION=$version" \
    --build-arg "SKILLHOLD_SOURCE_REVISION=$revision" --tag "skillhold-server:$version" . >&2
printf '%s\n' "skillhold-server:$version"
