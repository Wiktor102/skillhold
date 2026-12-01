#!/usr/bin/env python3
"""Offline SQLite + complete Library backup. Stop the server before invoking.

The --server-stopped flag is an operator assertion, not a live-backup lock.
Keep the service disabled/stopped until the command finishes. Restore never
changes credentials: use the same trusted server identity and protect the bundle.
Configuration, TLS keys and device-local data are excluded.
"""
import argparse
from contextlib import closing
import hashlib
import json
import os
from pathlib import Path
import shutil
import sqlite3
import stat
import sys
import warnings


class BackupError(ValueError):
    pass


def is_link(path):
    if path.is_symlink() or getattr(path, 'is_junction', lambda: False)():
        return True
    try:
        attributes = getattr(path.lstat(), 'st_file_attributes', 0)
    except FileNotFoundError:
        return False
    return bool(attributes & getattr(stat, 'FILE_ATTRIBUTE_REPARSE_POINT', 0x400))


def checked_path(value):
    path = Path(os.path.abspath(value))
    for part in (path, *path.parents):
        if is_link(part):
            raise BackupError("Symlink paths are not permitted")
    return path


def disjoint(paths):
    for i, path in enumerate(paths):
        for other in paths[i + 1:]:
            if path == other or path in other.parents or other in path.parents:
                raise BackupError("Source and destination paths must be separate")


def digest(path):
    descriptor = os.open(path, os.O_RDONLY | getattr(os, 'O_NOFOLLOW', 0))
    with os.fdopen(descriptor, 'rb') as stream:
        if not stat.S_ISREG(os.fstat(stream.fileno()).st_mode):
            raise BackupError('Links and special files are not permitted')
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def copy_file(source, destination):
    # Never follow a file link that appeared after inventory validation.
    descriptor = os.open(source, os.O_RDONLY | getattr(os, 'O_NOFOLLOW', 0))
    with os.fdopen(descriptor, 'rb') as stream:
        mode = os.fstat(stream.fileno()).st_mode
        if not stat.S_ISREG(mode):
            raise BackupError("Links and special files are not permitted")
        with open(destination, 'xb') as target:
            shutil.copyfileobj(stream, target)
    os.chmod(destination, 0o700 if mode & stat.S_IXUSR else 0o600)
    return destination


def inventory(root):
    result = {}
    for path in [root, *sorted(root.rglob('*'))]:
        mode = path.lstat().st_mode
        if is_link(path):
            raise BackupError('Links and reparse points are not permitted')
        key = path.relative_to(root).as_posix()
        if stat.S_ISDIR(mode):
            result[key] = {'kind': 'directory'}
        elif stat.S_ISREG(mode):
            if path.stat().st_nlink != 1:
                raise BackupError("Hard-linked files are not permitted")
            result[key] = {'kind': 'file', 'size': path.stat().st_size,
                           'sha256': digest(path),
                           'executable': bool(mode & stat.S_IXUSR)}
        else:
            raise BackupError("Links and special files are not permitted")
    return result


def assert_offline(paths):
    # Linux defense-in-depth only. No portable process check proves quiescence.
    if not Path('/proc/self/fd').exists():
        return
    incomplete_visibility = False
    for process in Path('/proc').iterdir():
        if not process.name.isdigit() or int(process.name) == os.getpid():
            continue
        try:
            # Other users' descriptors commonly are inaccessible on multiuser hosts.
            # The stopped-service assertion covers writers beyond this check.
            if process.stat().st_uid != os.geteuid():
                continue
            descriptors = list((process / 'fd').iterdir())
        except FileNotFoundError:
            continue
        except PermissionError:
            incomplete_visibility = True
            continue
        for fd in descriptors:
            try:
                target = Path(os.readlink(fd))
            except FileNotFoundError:
                continue
            except PermissionError:
                incomplete_visibility = True
                continue
            if any(target == root or root in target.parents or
                   str(target) in (str(root) + '-wal', str(root) + '-shm') for root in paths):
                raise BackupError("Server storage is open in another process; stop it first")
    if incomplete_visibility:
        warnings.warn(
            "Linux process inspection was incomplete because some same-user descriptors were inaccessible. "
            "Keep the server stopped. This check cannot prove it is stopped.",
            RuntimeWarning,
            stacklevel=2,
        )


def validate_database(path):
    with closing(sqlite3.connect(path.as_uri() + '?mode=ro&immutable=1', uri=True)) as database:
        if database.execute('PRAGMA integrity_check').fetchall() != [('ok',)]:
            raise BackupError("SQLite integrity check failed")


def private_tree(root):
    inventory(root)  # Reject copied links before changing any permissions.
    for path in [root, *root.rglob('*')]:
        executable = path.is_file() and bool(path.stat().st_mode & stat.S_IXUSR)
        os.chmod(path, 0o700 if path.is_dir() or executable else 0o600)


def make_fresh(path):
    if not path.parent.is_dir():
        raise BackupError("Destination parent must already exist")
    path.mkdir(mode=0o700)  # Fail even when an existing destination is empty.


def backup(database, store, destination, stopped):
    if not stopped:
        raise BackupError("Stop the server and pass --server-stopped")
    database, store, destination = map(checked_path, (database, store, destination))
    disjoint([database, store, destination])
    if not database.is_file() or not store.is_dir():
        raise BackupError("Database and complete revision store must exist")
    if database.stat().st_nlink != 1:
        raise BackupError("Hard-linked database is not permitted")
    assert_offline([database, store])
    before = inventory(store)
    db_before = digest(database)
    # Include WAL bytes in the change detection, even after an unclean shutdown.
    wal = checked_path(str(database) + '-wal')
    for suffix in ('-wal', '-shm', '-journal'):
        sidecar = checked_path(str(database) + suffix)
        if sidecar.exists() and (not sidecar.is_file() or sidecar.stat().st_nlink != 1):
            raise BackupError('SQLite sidecars must be ordinary unlinked files')
    wal_before = digest(wal) if wal.exists() and wal.stat().st_size else None
    make_fresh(destination)
    try:
        with closing(sqlite3.connect(database.as_uri() + '?mode=ro', uri=True)) as source:
            with closing(sqlite3.connect(destination / 'authority.sqlite3')) as target:
                source.backup(target)
                target.execute("PRAGMA journal_mode=DELETE")
        copied = destination / 'library-store'
        shutil.copytree(store, copied, symlinks=True, copy_function=copy_file)
        assert_offline([database, store])
        wal_after = digest(wal) if wal.exists() and wal.stat().st_size else None
        if before != inventory(store) or db_before != digest(database) or wal_before != wal_after:
            raise BackupError("Source changed during backup. Keep the server stopped.")
        if inventory(copied) != before:
            raise BackupError("Copied revision store differs from source")
        validate_database(destination / 'authority.sqlite3')
        private_tree(destination)
        manifest = {'format': 2, 'files': inventory(destination)}
        (destination / 'manifest.json').write_text(json.dumps(manifest, sort_keys=True), encoding='utf-8')
        os.chmod(destination / 'manifest.json', 0o600)
    except BaseException:
        shutil.rmtree(destination)
        raise


def verify(bundle):
    bundle = checked_path(bundle)
    actual = inventory(bundle)
    manifest = json.loads((bundle / 'manifest.json').read_text(encoding='utf-8'))
    if not isinstance(manifest, dict):
        raise BackupError('Invalid backup manifest')
    if manifest.get('format') != 2:
        raise BackupError('Unsupported backup format. Create a new backup with this version.')
    allowed = {'authority.sqlite3', 'library-store', 'manifest.json'}
    if any(item.name not in allowed for item in bundle.iterdir()):
        raise BackupError('Unexpected backup root')
    actual.pop('manifest.json', None)
    if manifest.get('files') != actual:
        raise BackupError("Backup inventory or hash mismatch")
    if not (bundle / 'authority.sqlite3').is_file() or not (bundle / 'library-store').is_dir():
        raise BackupError("Incomplete backup")
    validate_database(bundle / 'authority.sqlite3')
    return bundle


def restore(bundle, destination):
    bundle = verify(bundle)
    destination = checked_path(destination)
    disjoint([bundle, destination])
    make_fresh(destination)
    try:
        for item in bundle.iterdir():
            if item.name == 'manifest.json':
                continue
            if item.is_dir():
                shutil.copytree(item, destination / item.name, symlinks=True, copy_function=copy_file)
            else:
                copy_file(item, destination / item.name)
        private_tree(destination)
        # Check the source again and every restored byte before exposing success.
        verify(bundle)
        expected = inventory(bundle)
        expected.pop('manifest.json')
        if inventory(destination) != expected:
            raise BackupError("Restored inventory mismatch")
        validate_database(destination / 'authority.sqlite3')
    except BaseException:
        shutil.rmtree(destination)
        raise


def restore_docker(bundle, destination):
    destination = checked_path(destination)
    if any(destination.iterdir()):
        raise BackupError("Docker restore requires an empty data volume")

    staged = destination / 'restored'
    restore(bundle, staged)
    with closing(sqlite3.connect((staged / 'authority.sqlite3').as_uri() + '?mode=rw', uri=True)) as db, db:
        tables = {name for (name,) in db.execute("SELECT name FROM sqlite_master WHERE type = 'table'")}
        if not {'browser_sessions', 'pending_pairings'} <= tables:
            raise BackupError("Check the restored schema before clearing authority records")
        db.execute('DELETE FROM browser_sessions')
        db.execute('DELETE FROM pending_pairings')

    for path in [destination, staged, *staged.rglob('*')]:
        os.chown(path, 1654, 1654)
    destination.chmod(0o700)
    for item in staged.iterdir():
        item.rename(destination / item.name)
    staged.rmdir()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest='command', required=True)
    create = sub.add_parser('backup')
    for name in ('database', 'store', 'destination'):
        create.add_argument('--' + name, required=True)
    create.add_argument('--server-stopped', action='store_true')
    check = sub.add_parser('verify')
    check.add_argument('--bundle', required=True)
    for name in ('restore', 'restore-docker'):
        recover = sub.add_parser(name)
        recover.add_argument('--bundle', required=True)
        recover.add_argument('--destination', required=True)
    args = vars(parser.parse_args())
    command = args.pop('command')
    try:
        if command == 'backup':
            args['stopped'] = args.pop('server_stopped')
            backup(**args)
        elif command == 'verify':
            verify(args['bundle'])
        elif command == 'restore-docker':
            restore_docker(**args)
        else:
            restore(**args)
    except (OSError, ValueError, sqlite3.Error) as exc:
        # Deliberately omit exception payloads, paths, credentials and file bytes.
        print('Operation failed: ' + (str(exc) if isinstance(exc, BackupError) else 'invalid or inaccessible storage'), file=sys.stderr)
        return 1
    print('Operation completed.')
    return 0


if __name__ == '__main__':
    sys.exit(main())
