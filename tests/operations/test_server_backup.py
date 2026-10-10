import importlib.util
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
import tempfile
import unittest
import warnings
from unittest.mock import Mock, patch
from types import SimpleNamespace

SPEC = importlib.util.spec_from_file_location('server_backup', Path(__file__).parents[2] / 'scripts/server-backup.py')
backup = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(backup)


class BackupTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.database = self.root / 'authority.sqlite3'
        with sqlite3.connect(self.database) as db:
            db.execute('CREATE TABLE revisions (id TEXT PRIMARY KEY, content BLOB)')
            db.execute("INSERT INTO revisions VALUES ('synthetic-revision', X'000102FF')")
        db.close()
        self.store = self.root / 'store'
        self.canonical = self.root / 'custom-library'
        for directory in (self.store / 'revisions', self.store / 'journal', self.store / 'staging', self.canonical):
            directory.mkdir(parents=True)
            (directory / 'synthetic.bin').write_bytes(b'\x00\xffsynthetic\r\n')
        for suffix in ('-staging', '-projection-quarantine', '-delete-quarantine'):
            directory = self.root / ('.custom-library' + suffix)
            directory.mkdir()
            (directory / 'preserved.bin').write_bytes(b'preserved competing bytes')
        self.bundle = self.root / 'bundle'

    def create(self):
        backup.backup(self.database, self.store, self.canonical, self.bundle, True)

    def test_complete_roundtrip_private_modes_and_executable(self):
        executable = self.canonical / 'synthetic.bin'
        executable.chmod(0o755)
        self.create()
        target = self.root / 'restored'
        backup.restore(self.bundle, target)
        self.assertEqual(backup.inventory(self.store), backup.inventory(target / 'library-store'))
        self.assertEqual(backup.inventory(self.canonical), backup.inventory(target / 'library'))
        self.assertEqual((target / '.library-delete-quarantine/preserved.bin').read_bytes(), b'preserved competing bytes')
        with sqlite3.connect(target / 'authority.sqlite3') as db:
            self.assertEqual(db.execute('SELECT * FROM revisions').fetchall(), [('synthetic-revision', b'\x00\x01\x02\xff')])
        if os.name == 'posix':
            self.assertEqual((target / 'authority.sqlite3').stat().st_mode & 0o777, 0o600)
            self.assertEqual(target.stat().st_mode & 0o777, 0o700)
            self.assertEqual((target / 'library/synthetic.bin').stat().st_mode & 0o777, 0o700)

    def test_committed_wal_after_crash_is_included(self):
        code = "import sqlite3,os; c=sqlite3.connect(__import__('sys').argv[1]); c.execute('PRAGMA journal_mode=WAL'); c.execute(\"INSERT INTO revisions VALUES ('wal-revision', X'1122')\"); c.commit(); os._exit(0)"
        subprocess.run([sys.executable, '-c', code, str(self.database)], check=True)
        self.assertTrue(Path(str(self.database) + '-wal').exists())
        self.create()
        with sqlite3.connect(self.bundle / 'authority.sqlite3') as db:
            self.assertEqual(db.execute('SELECT COUNT(*) FROM revisions').fetchone(), (2,))

    def test_offline_assertion_and_live_process_rejected(self):
        with self.assertRaises(backup.BackupError):
            backup.backup(self.database, self.store, self.canonical, self.bundle, False)
        if Path('/proc/self/fd').exists():
            process = subprocess.Popen([sys.executable, '-c', "import sqlite3,sys; c=sqlite3.connect(sys.argv[1]); c.execute('SELECT * FROM revisions').fetchall(); print('ready',flush=True); sys.stdin.read()", str(self.database)], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
            try:
                self.assertEqual(process.stdout.readline().strip(), 'ready')
                with self.assertRaises(backup.BackupError):
                    self.create()
            finally:
                process.communicate('done')

    def test_links_existing_targets_and_overlap_rejected(self):
        (self.store / 'escape').symlink_to(self.canonical, target_is_directory=True)
        with self.assertRaises(backup.BackupError):
            self.create()
        (self.store / 'escape').unlink()
        self.create()
        with self.assertRaises(FileExistsError):
            backup.restore(self.bundle, self.store)
        with self.assertRaises(backup.BackupError):
            backup.restore(self.bundle, self.bundle / 'nested')
        linked = self.root / 'linked'
        linked.symlink_to(self.root, target_is_directory=True)
        with self.assertRaises(backup.BackupError):
            backup.restore(self.bundle, linked / 'restored')

    def test_hard_links_sidecar_links_and_corrupt_database_rejected(self):
        os.link(self.canonical / 'synthetic.bin', self.store / 'hard-link')
        with self.assertRaises(backup.BackupError):
            self.create()
        (self.store / 'hard-link').unlink()
        Path(str(self.database) + '-wal').symlink_to(self.canonical / 'synthetic.bin')
        with self.assertRaises(backup.BackupError):
            self.create()
        Path(str(self.database) + '-wal').unlink()
        self.database.write_bytes(b'not SQLite')
        with self.assertRaises(sqlite3.DatabaseError):
            self.create()
        self.assertFalse(self.bundle.exists())

    def test_changed_source_rejected_and_partial_bundle_removed(self):
        original = backup.copy_file
        def change_after_copy(source, destination):
            result = original(source, destination)
            if Path(source).parent == self.canonical:
                (self.canonical / 'concurrent.bin').write_bytes(b'concurrent edit')
            return result
        backup.copy_file = change_after_copy
        try:
            with self.assertRaises(backup.BackupError):
                self.create()
        finally:
            backup.copy_file = original
        self.assertFalse(self.bundle.exists())

    def test_proc_only_inspects_same_user_and_warns_on_denied_directory(self):
        if not hasattr(os, 'geteuid'):
            self.skipTest('Linux proc check')
        same = Mock(name='same_process')
        same.name = str(os.getpid() + 10000)
        same.stat.return_value = SimpleNamespace(st_uid=os.geteuid())
        same.__truediv__ = Mock(return_value=Mock(iterdir=Mock(side_effect=PermissionError)))
        other = Mock(name='other_process')
        other.name = str(os.getpid() + 10001)
        other.stat.return_value = SimpleNamespace(st_uid=os.geteuid() + 1)
        other.__truediv__ = Mock(side_effect=AssertionError('Must not inspect other-user descriptors'))
        with patch.object(Path, 'exists', return_value=True), patch.object(Path, 'iterdir', return_value=iter([other])):
            backup.assert_offline([self.database])
        with patch.object(Path, 'exists', return_value=True), patch.object(Path, 'iterdir', return_value=iter([same])):
            with self.assertWarnsRegex(RuntimeWarning, 'inspection was incomplete'):
                backup.assert_offline([self.database])

    def test_denied_descriptor_does_not_hide_later_readable_storage(self):
        if not hasattr(os, 'geteuid'):
            self.skipTest('Linux proc check')
        process = Mock()
        process.name = str(os.getpid() + 10000)
        process.stat.return_value = SimpleNamespace(st_uid=os.geteuid())
        process.__truediv__ = Mock(return_value=Mock(iterdir=Mock(return_value=['denied', 'readable'])))
        for target in (self.database, Path(str(self.database) + '-wal'), self.store / 'revisions/synthetic.bin', self.canonical / 'synthetic.bin'):
            with patch.object(Path, 'exists', return_value=True), patch.object(Path, 'iterdir', return_value=iter([process])), patch.object(os, 'readlink', side_effect=[PermissionError(), str(target)]):
                with self.assertRaisesRegex(backup.BackupError, 'storage is open'):
                    backup.assert_offline([self.database, self.store, self.canonical])
        with patch.object(Path, 'exists', return_value=True), patch.object(Path, 'iterdir', return_value=iter([process])), patch.object(os, 'readlink', side_effect=PermissionError()):
            with warnings.catch_warnings(record=True) as reported:
                warnings.simplefilter('always')
                backup.assert_offline([self.database])
            self.assertEqual(len(reported), 1)
            self.assertIn('cannot prove', str(reported[0].message))

    @unittest.skipUnless(sys.platform.startswith('linux'), 'Linux non-dumpable process')
    def test_actual_non_dumpable_unrelated_process_does_not_block_backup(self):
        code = "import ctypes,sys; assert ctypes.CDLL(None).prctl(4,0,0,0,0)==0; print('ready',flush=True); sys.stdin.read()"
        process = subprocess.Popen([sys.executable, '-c', code], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
        try:
            self.assertEqual(process.stdout.readline().strip(), 'ready')
            try:
                os.readlink('/proc/' + str(process.pid) + '/fd/0')
                inaccessible = False  # Privileged hosts may retain ptrace visibility.
            except PermissionError:
                inaccessible = True
            with warnings.catch_warnings(record=True) as reported:
                warnings.simplefilter('always')
                self.create()
            backup.verify(self.bundle)
            if inaccessible:
                self.assertTrue(any('inspection was incomplete' in str(item.message) for item in reported))
        finally:
            process.communicate('done', timeout=10)

    def test_windows_junction_and_reparse_attributes_rejected(self):
        path = Mock()
        path.is_symlink.return_value = False
        path.is_junction.return_value = True
        self.assertTrue(backup.is_link(path))
        path.is_junction.return_value = False
        path.lstat.return_value = SimpleNamespace(st_file_attributes=0x400)
        self.assertTrue(backup.is_link(path))
        path.lstat.return_value = SimpleNamespace(st_file_attributes=0)
        self.assertFalse(backup.is_link(path))

    def test_tamper_added_file_and_manifest_traversal_rejected(self):
        self.create()
        (self.bundle / 'library/synthetic.bin').write_bytes(b'tampered')
        with self.assertRaises(backup.BackupError):
            backup.restore(self.bundle, self.root / 'restored')
        self.assertFalse((self.root / 'restored').exists())
        manifest_path = self.bundle / 'manifest.json'
        manifest = json.loads(manifest_path.read_text())
        manifest['files']['../escape'] = {'kind': 'directory'}
        manifest_path.write_text(json.dumps(manifest))
        with self.assertRaises(backup.BackupError):
            backup.verify(self.bundle)


if __name__ == '__main__':
    unittest.main()
