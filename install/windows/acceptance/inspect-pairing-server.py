"""Export only synthetic pairing references from an isolated server, read-only."""

import argparse
import datetime as dt
import hashlib
import json
import os
from pathlib import Path
import sqlite3
import stat
import uuid


def checked(path: Path) -> Path:
    absolute = path.absolute()
    for candidate in (absolute, *absolute.parents):
        if candidate.exists():
            metadata = candidate.lstat()
            if metadata.st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT:
                raise ValueError("Reparse ancestor refused")
    return absolute


def inspect(manifest_path: Path) -> dict:
    repository = Path(__file__).absolute().parents[3]
    artifacts = checked(repository / ".artifacts/windows-acceptance")
    manifest_path = checked(manifest_path)
    if manifest_path.parent != artifacts or manifest_path.stat().st_size > 16384:
        raise ValueError("Manifest path refused")
    manifest_bytes = manifest_path.read_bytes()
    manifest = json.loads(manifest_bytes)
    root = checked(Path(manifest["root"]))
    if root.parent != artifacts / "servers" or str(uuid.UUID(root.name)) != root.name:
        raise ValueError("Server root refused")
    if manifest["schemaVersion"] != 2 or manifest["data"] != "new-empty-isolated":
        raise ValueError("Server fixture refused")
    database = checked(root / "authority.db")
    with sqlite3.connect(database.as_uri() + "?mode=ro", uri=True, timeout=5) as connection:
        enrollment_count = connection.execute("SELECT COUNT(*) FROM devices").fetchone()[0]
        rows = connection.execute(
            "SELECT pairing_id, state, created_at, expires_at, device_id "
            "FROM pending_pairings ORDER BY created_at LIMIT 128"
        ).fetchall()
    pairings = []
    for pairing_id, state, created_at, expires_at, device_id in rows:
        if state not in {"pending", "approved", "rejected", "expired", "claimed"}:
            raise ValueError("Unknown pairing state")
        pairings.append(
            {
                "pairingId": str(uuid.UUID(pairing_id)),
                "state": state,
                "createdUtc": dt.datetime.fromisoformat(created_at).isoformat(),
                "expiresUtc": dt.datetime.fromisoformat(expires_at).isoformat(),
                "deviceId": str(uuid.UUID(device_id)) if device_id else None,
            }
        )
    return {
        "schemaVersion": 1,
        "status": "OBSERVED",
        "scope": "synthetic-server-read-only",
        "collectedUtc": dt.datetime.now(dt.timezone.utc).isoformat(),
        "serverReference": root.name,
        "manifestSha256": hashlib.sha256(manifest_bytes).hexdigest(),
        "enrollmentCount": enrollment_count,
        "pairings": pairings,
        "firstAppliedRevision": None,
        "firstAppliedHash": None,
    }


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--manifest", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    report = inspect(args.manifest)
    output = checked(args.output)
    base = checked(Path(__file__).absolute().parents[3] / ".artifacts/windows-acceptance/pairing")
    if not output.is_relative_to(base) or output.suffix != ".json":
        raise ValueError("Output path refused")
    with output.open("x", encoding="utf-8") as handle:
        json.dump(report, handle, indent=2)
        handle.write(os.linesep)
    print(f"OBSERVED: {len(report['pairings'])} pairing references, {report['enrollmentCount']} enrollments")


if __name__ == "__main__":
    main()
