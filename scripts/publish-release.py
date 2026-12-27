#!/usr/bin/env python3
"""Publish verified release files and the server image. An existing version is never replaced."""
import argparse
import json
import os
from pathlib import Path
import subprocess

from release import REPOSITORY, ROOT, command, source

IMAGE = 'ghcr.io/wiktor102/skillhold-server'


def run(*args):
    subprocess.run(args, cwd=ROOT, check=True)


def release_exists(tag):
    # Listing tells a missing release apart from a failed request.
    pages = json.loads(command('gh', 'api', '--paginate', '--slurp', f'repos/{REPOSITORY}/releases?per_page=100'))
    return any(release['tag_name'] == tag for page in pages for release in page)


def image_exists(name):
    result = subprocess.run(['docker', 'manifest', 'inspect', name], capture_output=True, text=True)
    if result.returncode == 0:
        return True
    error = result.stderr.strip()
    if error in ('manifest unknown', f'no such manifest: {name}') or error.startswith('manifest unknown:'):
        return False
    raise ValueError(f'Could not check the server image {name}: {error}')


def publish(directory, version, commit):
    tag, image = 'v' + version, f'{IMAGE}:{version}'
    run('python3', 'scripts/verify-release.py', str(directory))
    if image_exists(image):
        raise ValueError('This version of the server image already exists; choose a new version')
    if command('gh', 'api', f'repos/{REPOSITORY}/commits/{tag}', '--jq', '.sha') != commit:
        raise ValueError('The release tag on GitHub no longer matches the verified source')
    notes = f"""Skillhold {version} was built from `{commit}`.

To install the app on a computer, open **Devices → Add device** on your server.
Before trusting `Skillhold.cer`, compare its SHA-256 fingerprint with the one from whoever runs the server.

To upgrade the server, back up your data and set `SKILLHOLD_IMAGE={image}`.
See the [publishing guide](https://github.com/{REPOSITORY}/blob/{tag}/operations/releasing.md) for verification and rollback.
"""
    # The release becomes public last, so nobody sees it without its files or server image.
    run('gh', 'release', 'create', tag, *map(str, sorted(directory.iterdir())), '--repo', REPOSITORY, '--verify-tag',
        '--draft', '--title', f'Skillhold {version}', '--notes', notes, *(['--prerelease'] if '-rc.' in version else []))
    run('docker', 'tag', f'skillhold-server:{version}', image)
    # GHCR can reject the image index after accepting only the build attestation.
    run('docker', 'push', '--platform', 'linux/amd64', image)
    run('gh', 'release', 'edit', tag, '--repo', REPOSITORY, '--draft=false',
        '--latest=false' if '-rc.' in version else '--latest')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=Path, nargs='?', help='Prepared release files. Omit to only check that VERSION is unused')
    args = parser.parse_args()
    version, commit = source()
    if release_exists('v' + version):
        parser.error('This version already has a release or a draft; choose a new version')
    if args.directory:
        if os.environ.get('GITHUB_ACTIONS') != 'true':
            parser.error('Publishing is restricted to the GitHub workflow')
        publish(args.directory.resolve(), version, commit)


if __name__ == '__main__':
    main()
