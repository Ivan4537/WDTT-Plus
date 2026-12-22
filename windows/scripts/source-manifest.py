"""Verify build inputs and record provenance; no network or publication policy."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import sys
from pathlib import Path, PurePosixPath

sys.dont_write_bytecode = True
from package_version import read_release_date

GENERATED_DIRS = {"bin", "obj", ".gradle", ".kotlin", ".vs", "TestResults", "__pycache__"}
GENERATED_FILES = {"app/src/main/assets/server", "app/src/main/assets/server-operation"}


def digest(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def safe_name(name: str) -> bool:
    p = PurePosixPath(name)
    return bool(name) and not p.is_absolute() and p.as_posix() == name and not any(
        part in {".", ".."} or ":" in part or "\\" in part for part in p.parts)


def verify(root: Path, manifest: dict) -> None:
    files = manifest.get("files", {})
    if manifest.get("format") != 1 or not isinstance(files, dict) or not files:
        raise ValueError("Missing source manifest")
    if len({name.casefold() for name in files}) != len(files):
        raise ValueError("Case-colliding source names")
    for name, expected in files.items():
        if not safe_name(name) or not isinstance(expected, str) or len(expected) != 64:
            raise ValueError("Invalid source entry")
        path = root / name
        if path.is_symlink() or not path.is_file() or digest(path) != expected:
            raise ValueError("Source differs from snapshot: " + name)
    # Only build outputs may be added to a clean snapshot. A second source file,
    # private link, local settings or .git tree must not silently enter this build.
    for directory, subdirs, names in os.walk(root, followlinks=False):
        parent = Path(directory)
        for name in subdirs[:]:
            child = parent / name
            rel = child.relative_to(root).as_posix()
            if child.is_symlink():
                raise ValueError("Source directory link: " + rel)
            if name in GENERATED_DIRS or rel == "windows/artifacts":
                subdirs.remove(name)
        for name in names:
            path = parent / name
            rel = path.relative_to(root).as_posix()
            if path.is_symlink():
                raise ValueError("Source file link: " + rel)
            if rel not in files and rel not in GENERATED_FILES:
                raise ValueError("Unexpected build input: " + rel)


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", type=Path, required=True)
    parser.add_argument("--manifest", type=Path, required=True)
    parser.add_argument("--receipt", type=Path)
    parser.add_argument("--payload-manifest", type=Path)
    parser.add_argument("--release-mode", choices=("development", "authenticode", "unsigned-beta", "unsigned-stable"), default="development")
    args = parser.parse_args()
    manifest = json.loads(args.manifest.read_text(encoding="utf-8-sig"))
    verify(args.root.resolve(), manifest)
    if args.receipt:
        if not args.payload_manifest:
            parser.error("--receipt requires --payload-manifest")
        value = {"format": 1, "source": manifest,
                 "release_mode": args.release_mode,
                 "release_date": read_release_date(args.root),
                 "payload_manifest_sha256": digest(args.payload_manifest),
                 "publication_ready": False}
        args.receipt.write_text(json.dumps(value, sort_keys=True, indent=2) + "\n", encoding="utf-8")
    print("Source inputs match the snapshot. This is not a publication audit.")


if __name__ == "__main__":
    main()
