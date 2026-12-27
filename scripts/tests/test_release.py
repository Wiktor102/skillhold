"""Release validation and immutable publication tests using disposable fixtures."""
import contextlib
import io
import sys
import importlib.util
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]


def load(name):
    spec = importlib.util.spec_from_file_location(name.replace('-', '_'), ROOT / 'scripts' / (name + '.py'))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


release = load('release')
with patch.object(sys, 'path', [str(ROOT / 'scripts'), *sys.path]):
    publisher = load('publish-release')


class SourceTests(unittest.TestCase):
    def fixture(self, path):
        subprocess.run(['git', 'init', '-q', str(path)], check=True)
        (path / 'VERSION').write_text('0.8.0-rc.1\n')
        subprocess.run(['git', '-C', str(path), 'add', 'VERSION'], check=True)
        subprocess.run(['git', '-C', str(path), '-c', 'user.name=Synthetic', '-c', 'user.email=synthetic@example.invalid', 'commit', '-qm', 'Fixture source'], check=True)
        subprocess.run(['git', '-C', str(path), 'tag', 'v0.8.0-rc.1'], check=True)

    def test_exact_tagged_clean_source_passes_without_network(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            self.fixture(root)
            with patch.object(release, 'ROOT', root):
                version, commit = release.source()
                self.assertEqual(version, '0.8.0-rc.1')
                self.assertEqual(len(commit), 40)
                with self.assertRaisesRegex(ValueError, 'conflicts'):
                    release.source('0.8.0')
                (root / 'untracked').write_text('dirty')
                with self.assertRaisesRegex(ValueError, 'clean'):
                    release.source()

    def test_dry_run_does_not_contact_remote_services(self):
        output = io.StringIO()
        with patch.object(release, 'source', return_value=('0.8.0-rc.1', 'a' * 40)), patch.object(release, 'command') as remote, patch.object(sys, 'argv', ['release.py', '--dry-run']), contextlib.redirect_stdout(output):
            release.main()
        remote.assert_not_called()
        self.assertFalse(json.loads(output.getvalue())['dispatched'])

    def test_stable_requires_same_core_rc_and_acceptance_evidence(self):
        for arguments in ([], ['--validated-rc', 'v0.7.0-rc.1', '--rc-evidence', 'https://example.invalid/evidence'], ['--validated-rc', 'v0.8.0-rc.1']):
            with self.subTest(arguments=arguments), patch.object(release, 'source', return_value=('0.8.0', 'a' * 40)), patch.object(sys, 'argv', ['release.py', *arguments]), contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                release.main()

    def test_public_version_bounds(self):
        for value in ('65535.0.0', '0.65536.0', '0.0.65536', '0.8.0-rc.50000', '00.8.0'):
            with self.subTest(value=value), self.assertRaises(ValueError):
                release.public_version(value)
        self.assertEqual(release.public_version('65534.65535.65535-rc.49999'), '65534.65535.65535-rc.49999')

    def test_development_version_is_rejected(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            (root / 'VERSION').write_text('0.8.0-dev.123')
            with patch.object(release, 'ROOT', root), self.assertRaisesRegex(ValueError, 'stable or rc'):
                release.source()


class PublicationTests(unittest.TestCase):
    VERSION = '0.8.0-rc.1'
    COMMIT = 'a' * 40

    def publish(self, releases=(), image_exists=False, remote_commit=COMMIT, arguments=('/synthetic',)):
        """Run the script against synthetic GitHub answers and return the commands that change something."""
        def command(*args):
            return remote_commit if '--jq' in args else json.dumps([[{'tag_name': tag} for tag in releases]])

        with patch.object(publisher, 'source', return_value=(self.VERSION, self.COMMIT)), \
                patch.object(publisher, 'command', side_effect=command), \
                patch.object(publisher, 'image_exists', return_value=image_exists), \
                patch.object(publisher, 'run') as run, patch.object(Path, 'iterdir', return_value=[Path('/synthetic/release.json')]), \
                patch.dict(publisher.os.environ, GITHUB_ACTIONS='true'), \
                patch.object(sys, 'argv', ['publish-release.py', *arguments]), contextlib.redirect_stderr(io.StringIO()):
            try:
                publisher.main()
                failed = False
            except (SystemExit, ValueError):
                failed = True
        return failed, [call.args[:3] for call in run.call_args_list if 'scripts/verify-release.py' not in call.args]

    def test_only_a_missing_manifest_allows_a_new_image(self):
        image = f'{publisher.IMAGE}:{self.VERSION}'
        with patch.object(publisher.subprocess, 'run') as inspect:
            inspect.return_value.returncode = 0
            self.assertTrue(publisher.image_exists(image))
            inspect.return_value.returncode = 1
            for error in ('manifest unknown', f'no such manifest: {image}', 'manifest unknown: tag missing'):
                inspect.return_value.stderr = error + '\n'
                self.assertFalse(publisher.image_exists(image))
            for error in ('TLS handshake timeout', 'unauthorized', '503 Service Unavailable', ''):
                inspect.return_value.stderr = error
                with self.assertRaisesRegex(ValueError, 'Could not check'):
                    publisher.image_exists(image)

    def test_release_becomes_public_after_its_files_and_image(self):
        failed, commands = self.publish(releases=['v0.7.0'])
        self.assertFalse(failed)
        self.assertEqual([args[:2] if args[0] == 'docker' else args for args in commands],
                         [('gh', 'release', 'create'), ('docker', 'tag'), ('docker', 'push'), ('gh', 'release', 'edit')])

    def test_existing_version_or_moved_tag_changes_nothing(self):
        for state in (dict(releases=['v0.8.0-rc.1']), dict(image_exists=True), dict(remote_commit='b' * 40)):
            with self.subTest(state=state):
                self.assertEqual(self.publish(**state), (True, []))

    def test_check_without_files_never_publishes(self):
        self.assertEqual(self.publish(arguments=()), (False, []))


if __name__ == '__main__':
    unittest.main()
