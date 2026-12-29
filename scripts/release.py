#!/usr/bin/env python3
"""Validate release source and optionally initiate the protected CI workflow."""
import argparse
import json
from pathlib import Path
import re
import subprocess
from urllib.parse import urlsplit

ROOT = Path(__file__).resolve().parents[1]
REPOSITORY = 'Wiktor102/skillhold'


def command(*args):
    return subprocess.check_output(args, cwd=ROOT, text=True).strip()


def public_version(value):
    match = re.fullmatch(r'(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-rc\.([1-9][0-9]*))?', value)
    if not match:
        raise ValueError('VERSION must be a stable or rc product version')
    major, minor, patch = map(int, match.groups()[:3])
    if major > 65534 or minor > 65535 or patch > 65535 or (match[4] and int(match[4]) > 49999):
        raise ValueError('VERSION exceeds Windows package version bounds')
    return value


def source(version=None, tagged=True):
    actual = public_version((ROOT / 'VERSION').read_text().strip())
    if version is not None and version != actual:
        raise ValueError('Requested version conflicts with VERSION')
    if command('git', 'status', '--porcelain', '--untracked-files=all'):
        raise ValueError('Release source must be clean, including untracked files')
    commit = command('git', 'rev-parse', 'HEAD')
    if tagged and command('git', 'rev-parse', f'refs/tags/v{actual}^{{commit}}') != commit:
        raise ValueError('Release requires an existing vVERSION tag at HEAD')
    return actual, commit


def check_candidate(version, tag, evidence):
    if '-rc.' in version:
        if tag or evidence:
            raise ValueError('RC evidence is for stable publication only')
        return
    url = urlsplit(evidence)
    if (not tag or not tag.startswith(f'v{version}-rc.')
            or url.scheme != 'https' or not url.hostname or url.username or url.password
            or any(c.isspace() for c in evidence)):
        raise ValueError('Stable release requires --validated-rc vVERSION-rc.N and --rc-evidence HTTPS_URL')
    public_version(tag[1:])


def tag_exists(version, commit):
    """Check that GitHub can release this commit, and whether its version tag is already there."""
    try:
        on_main = command('gh', 'api', f'repos/{REPOSITORY}/compare/{commit}...main', '--jq', '.status') in ('ahead', 'identical')
    except subprocess.CalledProcessError as error:
        raise ValueError('Could not find this commit on GitHub. Push it to main first') from error
    if not on_main:
        raise ValueError('This commit is not on main on GitHub. Merge it first')
    tags = command('gh', 'api', f'repos/{REPOSITORY}/git/matching-refs/tags/v{version}', '--jq', '.[].ref').splitlines()
    if f'refs/tags/v{version}' not in tags:
        return False
    if command('gh', 'api', f'repos/{REPOSITORY}/commits/v{version}', '--jq', '.sha') != commit:
        raise ValueError(f'v{version} already belongs to another commit. Choose a new VERSION')
    return True


def confirm(version, commit, exists):
    tag = f'the existing tag v{version}' if exists else f'a new tag v{version}, which cannot be moved or deleted later'
    print(f'Release Skillhold {version} from commit {commit[:12]} with {tag}.')
    try:
        return input('Continue? [y/N] ').strip().lower() in ('y', 'yes')
    except EOFError:
        raise ValueError('Confirm in a terminal, or pass --yes') from None


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--version')
    parser.add_argument('--dry-run', action='store_true', help='Validate locally without contacting GitHub (the default)')
    parser.add_argument('--dispatch', action='store_true', help='Tag this commit on GitHub and start the release workflow')
    parser.add_argument('--yes', action='store_true', help='With --dispatch, skip the confirmation')
    parser.add_argument('--validated-rc', help='Stable only: published same-core prerelease tag')
    parser.add_argument('--rc-evidence', default='', help='Stable only: HTTPS evidence for native install/update and Docker acceptance')
    args = parser.parse_args()
    try:
        version, commit = source(args.version, tagged=False)
        check_candidate(version, args.validated_rc, args.rc_evidence)
        if args.dry_run and args.dispatch:
            raise ValueError('--dry-run and --dispatch cannot be combined')
        run = None
        if args.dispatch:
            exists = tag_exists(version, commit)
            if not args.yes and not confirm(version, commit, exists):
                raise ValueError('Cancelled. Nothing was tagged or published')
            if not exists:
                command('gh', 'api', f'repos/{REPOSITORY}/git/refs', '-f', f'ref=refs/tags/v{version}', '-f', f'sha={commit}')
            run = command('gh', 'workflow', 'run', 'publish-release.yml', '--repo', REPOSITORY, '--ref', f'v{version}',
                    '-f', f'version={version}', '-f', f'validated_rc={args.validated_rc or ""}', '-f', f'rc_evidence={args.rc_evidence}')
        print(json.dumps({'version': version, 'commit': commit, 'tag': f'v{version}', 'repository': REPOSITORY,
                          'dispatched': args.dispatch, 'run': run, 'workflow': 'publish-release.yml'}))
    except (ValueError, OSError, subprocess.CalledProcessError) as error:
        parser.error(str(error))


if __name__ == '__main__':
    main()
