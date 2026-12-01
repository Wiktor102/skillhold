#!/bin/sh
set -eu

if [ "$#" -gt 1 ]; then
    printf 'Usage: %s [image-repository]\n' "$0" >&2
    exit 2
fi

cd "$(dirname "$0")/.."
revision=$(git rev-parse HEAD)
base_version=$(tr -d '\r\n' < VERSION)
version="${base_version%%-*}-dev.$(printf '%.12s' "$revision")"
if [ -n "$(git status --porcelain --untracked-files=normal)" ]; then
    version="$version.dirty"
fi

image="${1:-skillhold-server}:$version"
docker build --build-arg "SKILLHOLD_BUILD_VERSION=$version" \
    --build-arg "SKILLHOLD_SOURCE_REVISION=$revision" --tag "$image" . >&2
printf '%s\n' "$image"
