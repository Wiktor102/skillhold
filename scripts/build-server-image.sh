#!/bin/sh
# Builds the server image and prints its versioned tag. --release requires a clean, tagged VERSION.
set -eu

cd "$(dirname "$0")/.."
revision=$(git rev-parse HEAD)
if [ "${1-}" = --release ]; then
    version=$(PYTHONPATH=scripts python3 -c 'import release; print(release.source()[0])')
else
    version="$(sed 's/-.*//' VERSION)-dev.$(printf '%.12s' "$revision")"
    if [ -n "$(git status --porcelain)" ]; then
        version="$version.dirty"
    fi
fi

docker build --build-arg "SKILLHOLD_BUILD_VERSION=$version" \
    --build-arg "SKILLHOLD_SOURCE_REVISION=$revision" --tag "skillhold-server:$version" . >&2
printf '%s\n' "skillhold-server:$version"
