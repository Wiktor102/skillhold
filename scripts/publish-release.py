#!/usr/bin/env python3
"""Publish verified prepared bytes; refuse all existing releases and container tags."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

REPOSITORY = 'Wiktor102/skillhold'
IMAGE = 'ghcr.io/wiktor102/skillhold-server'


def run(*args):
    return subprocess.check_output(args, text=True).strip()


def release_state(tag):
    # Listing distinguishes an absent release from network/authentication errors.
    releases = json.loads(run('gh', 'api', '--paginate', '--slurp', f'repos/{REPOSITORY}/releases?per_page=100'))
    return next((release for page in releases for release in page if release['tag_name'] == tag), None)


def image_absent(version):
    pages = json.loads(run('gh', 'api', '--paginate', '--slurp', '/users/Wiktor102/packages?package_type=container&per_page=100'))
    for page in pages:
        for package in page:
            if package['name'] == 'skillhold-server':
                versions = json.loads(run('gh', 'api', '--paginate', '--slurp', '/users/Wiktor102/packages/container/skillhold-server/versions?per_page=100'))
                if any(version in record['metadata']['container']['tags'] for batch in versions for record in batch):
                    raise ValueError('Versioned container image already exists; choose a new version')


def available(version):
    if release_state('v' + version):
        raise ValueError('Existing release cannot be replaced, including drafts; choose a new version')
    image_absent(version)


def publish(directory, version, commit, image):
    subprocess.run(['python3', 'scripts/verify-release.py', str(directory), commit], check=True)
    available(version)
    tag = 'v' + version
    labels = json.loads(run('docker', 'image', 'inspect', image, '--format', '{{json .Config.Labels}}'))
    if labels.get('org.opencontainers.image.version') != version or labels.get('org.opencontainers.image.revision') != commit:
        raise ValueError('Server image version or source differs from the release')
    if run('gh', 'api', f'repos/{REPOSITORY}/commits/{tag}', '--jq', '.sha') != commit:
        raise ValueError('Remote release tag no longer matches the verified source')
    files = sorted(path for path in directory.iterdir() if path.is_file())
    if any(path.is_dir() for path in directory.iterdir()):
        raise ValueError('Prepared release must contain standalone assets only')
    notes = f"""Skillhold {version} was built from `{commit}`.

Use **Devices → Add device** on your server for the pinned Linux command or Windows x64 MSIX.
Before trusting `Skillhold.cer`, confirm the SHA-256 fingerprint independently with your operator.
The signed catalog consists of `release.json` and `release.sig`.

For Compose, back up your data and set `SKILLHOLD_IMAGE={IMAGE}:{version}`.
The dashboard updates companions only.
See the [operator guide](https://github.com/{REPOSITORY}/blob/{tag}/operations/releasing.md)
for verification, deployment and rollback limits.
"""
    with tempfile.NamedTemporaryFile(mode='w', suffix='.md') as body:
        body.write(notes)
        body.flush()
        run('gh', 'release', 'create', tag, '--repo', REPOSITORY, '--verify-tag', '--target', commit,
            '--draft', '--title', f'Skillhold {version}', '--notes-file', body.name,
            *(['--prerelease'] if '-rc.' in version else []))
    if files:
        run('gh', 'release', 'upload', tag, '--repo', REPOSITORY, *(str(path) for path in files))
    subprocess.run(['docker', 'tag', image, f'{IMAGE}:{version}'], check=True)
    subprocess.run(['docker', 'push', f'{IMAGE}:{version}'], check=True)
    run('gh', 'release', 'edit', tag, '--repo', REPOSITORY, '--draft=false', '--latest=false' if '-rc.' in version else '--latest')


def main():
    if len(sys.argv) == 3 and sys.argv[1] == '--check':
        from release import source
        version, _ = source(sys.argv[2])
        available(version)
        return
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=Path)
    parser.add_argument('version')
    parser.add_argument('commit')
    parser.add_argument('--image', required=True)
    args = parser.parse_args()
    if os.environ.get('GITHUB_ACTIONS') != 'true':
        parser.error('Publication is restricted to the protected GitHub workflow')
    from release import source
    if source(args.version)[1] != args.commit:
        parser.error('Commit differs from the selected release tag')
    publish(args.directory, args.version, args.commit, args.image)


if __name__ == '__main__':
    main()
