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
    def test_existing_published_release_never_uploads_or_pushes(self):
        with patch.object(publisher.subprocess, 'run') as invoked, patch.object(publisher, 'release_state', return_value={'draft': False}), self.assertRaisesRegex(ValueError, 'cannot be replaced'):
            publisher.publish(Path('/synthetic'), '0.8.0', 'a' * 40, 'synthetic')
        self.assertEqual(invoked.call_count, 1)  # verification only

    def test_existing_container_version_is_rejected(self):
        responses = [json.dumps([[{'name': 'skillhold-server'}]]), json.dumps([[{'metadata': {'container': {'tags': ['0.8.0']}}}]])]
        with patch.object(publisher, 'run', side_effect=responses), self.assertRaisesRegex(ValueError, 'already exists'):
            publisher.image_absent('0.8.0')

    def test_registry_inventory_failure_never_publishes(self):
        with patch.object(publisher, 'release_state', return_value=None), patch.object(publisher, 'run', side_effect=subprocess.CalledProcessError(1, 'gh')), self.assertRaises(subprocess.CalledProcessError):
            publisher.available('0.8.0')

    def test_existing_draft_is_rejected(self):
        with patch.object(publisher, 'release_state', return_value={'draft': True}), patch.object(publisher, 'image_absent') as registry, self.assertRaisesRegex(ValueError, 'including drafts'):
            publisher.available('0.8.0')
        registry.assert_not_called()

    def test_missing_package_and_missing_version_are_available(self):
        for responses in ([json.dumps([[]])], [json.dumps([[{'name': 'skillhold-server'}]]), json.dumps([[{'metadata': {'container': {'tags': ['0.7.0']}}}]])]):
            with patch.object(publisher, 'run', side_effect=responses):
                publisher.image_absent('0.8.0')


if __name__ == '__main__':
    unittest.main()
