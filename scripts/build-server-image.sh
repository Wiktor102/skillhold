#!/bin/sh
# Builds the server image and prints its versioned tag.
set -eu

cd "$(dirname "$0")/.."
if [ "$#" = 1 ] && [ "$1" = --release ]; then
    version=$(python3 -c 'import sys; sys.path.insert(0, "scripts"); import release; print(release.source()[0])')
elif [ "$#" = 0 ]; then
    version="$(sed 's/-.*//' VERSION)-dev.$(git rev-parse HEAD | cut -c1-12)"
    if [ -n "$(git status --porcelain)" ]; then
        version="$version.dirty"
    fi
else
    echo "Usage: $0 [--release]" >&2
    exit 2
fi
revision=$(git rev-parse HEAD)

docker build --build-arg "SKILLHOLD_BUILD_VERSION=$version" \
    --build-arg "SKILLHOLD_SOURCE_REVISION=$revision" --tag "skillhold-server:$version" . >&2
printf '%s\n' "skillhold-server:$version"
