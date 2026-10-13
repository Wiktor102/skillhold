#!/usr/bin/env python3
"""Validate an explicitly trusted Windows development bundle and optionally repin its key."""
import argparse
import json
import stat
import re
import unicodedata
import zipfile
from pathlib import Path


RUNTIME_FILES = ["hostfxr.dll", "hostpolicy.dll", "coreclr.dll", "clrjit.dll", "System.Private.CoreLib.dll"]
COMPONENTS = [("bin", "Skillhold.Agent"), ("bin/updater", "Skillhold.Updater"), ("bin/tray", "Skillhold.Tray")]


def read_json(source, name):
    if source.getinfo(name).file_size > 8 * 1024 * 1024:
        raise ValueError("Windows component metadata is too large")
    return json.loads(source.read(name))


def validate_components(source, names):
    required = ["bin/Skillhold.Tray.exe", "version.json", "release-public-key.pem",
                "bin/updater/WindowsLifecycle.ps1", "bin/updater/UpdateLifecycle.ps1"]
    for directory, assembly in COMPONENTS:
        required.extend(f"{directory}/{assembly}{extension}" for extension in
                        [".exe", ".dll", ".deps.json", ".runtimeconfig.json"])
        required.extend(f"{directory}/{name}" for name in RUNTIME_FILES)
    if any(name not in names or source.getinfo(name).file_size == 0 for name in required):
        raise ValueError("Windows native companion bundle is incomplete")
    for directory, assembly in COMPONENTS:
        runtime = read_json(source, f"{directory}/{assembly}.runtimeconfig.json")
        options = runtime.get("runtimeOptions", {})
        if options.get("framework") or options.get("frameworks") or not options.get("includedFrameworks"):
            raise ValueError("Windows component must include a self-contained runtime")
        dependencies = read_json(source, f"{directory}/{assembly}.deps.json")
        target_name = dependencies.get("runtimeTarget", {}).get("name")
        target = dependencies.get("targets", {}).get(target_name)
        if not target:
            raise ValueError("Windows component dependency target is missing")
        for library in target.values():
            assets = list(library.get("runtime", {})) + list(library.get("native", {}))
            assets.extend(name for name, metadata in library.get("runtimeTargets", {}).items()
                          if metadata.get("rid") == "win-x64" and metadata.get("assetType") in ["runtime", "native"])
            for asset in assets:
                if asset.endswith("/_._") or asset == "_._":
                    continue
                # Publish flattens runtime assets; some native dependencies retain their subdirectory.
                candidates = [f"{directory}/{asset}", f"{directory}/{asset.rsplit('/', 1)[-1]}"]
                if not any(name in names and source.getinfo(name).file_size > 0 for name in candidates):
                    raise ValueError("Windows component dependency payload is incomplete")


def inspect_archive(archive, version, source_commit, input_fingerprint, public_key=None):
    with zipfile.ZipFile(archive) as source:
        entries = source.infolist()
        if len(entries) > 10000 or sum(entry.file_size for entry in entries) > 1024 * 1024 * 1024:
            raise ValueError("Windows archive exceeds development import limits")
        names = [entry.filename for entry in entries]
        if len(set(names)) != len(names):
            raise ValueError("Windows archive contains duplicate paths")
        normalized = set()
        for entry in entries:
            portable = unicodedata.normalize("NFC", entry.filename.rstrip("/")).casefold()
            if portable in normalized:
                raise ValueError("Windows archive contains duplicate paths after case or Unicode normalization")
            normalized.add(portable)
            parts = entry.filename.rstrip("/").split("/")
            if any(not part or part in (".", "..") or "\\" in part or ":" in part for part in parts):
                raise ValueError("Windows archive contains an unsafe path")
            if any(part.endswith((".", " ")) or any(ord(char) < 32 or char in '<>"|?*' for char in part)
                   or re.fullmatch(r"(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\..*)?", part, re.I) for part in parts):
                raise ValueError("Windows archive contains a non-portable path")
            if entry.filename.startswith("/") or stat.S_ISLNK(entry.external_attr >> 16):
                raise ValueError("Windows archive contains a link or absolute path")
        validate_components(source, names)
        if source.getinfo("version.json").file_size > 65536:
            raise ValueError("Windows version metadata is too large")
        metadata = json.loads(source.read("version.json"))
        expected = {"version": version, "sourceCommit": source_commit,
                    "inputFingerprint": input_fingerprint, "buildHost": "windows", "component": "client"}
        if any(metadata.get(name) != value for name, value in expected.items()):
            raise ValueError("Windows bundle source identity or native build host does not match")
        if public_key is not None:
            contents = [(entry, source.read(entry.filename)) for entry in entries]
    if public_key is not None:
        key = Path(public_key).read_bytes()
        with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as destination:
            for entry, content in contents:
                destination.writestr(entry, key if entry.filename == "release-public-key.pem" else content)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archive", type=Path, required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--source-commit", required=True)
    parser.add_argument("--input-fingerprint", required=True)
    parser.add_argument("--public-key", type=Path)
    args = parser.parse_args()
    inspect_archive(args.archive, args.version, args.source_commit, args.input_fingerprint, args.public_key)


if __name__ == "__main__":
    main()
