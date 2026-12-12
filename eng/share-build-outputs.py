#!/usr/bin/env python3
# Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
# SPDX-License-Identifier: MIT

"""Carries a checkout's build outputs from the job that built them to the jobs that test them.

pack archives every file git does not track (the build's bin and obj folders, the regenerated runtime pack), leaving
out node_modules, which npm ci restores from the lock file, and prints the archive's SHA-256. unpack extracts such an
archive into a checkout of the same commit after checking that SHA-256; it refuses an archive that would write a
tracked file, a path outside the checkout, or a link.
"""

from __future__ import annotations

import argparse
import hashlib
from pathlib import Path, PurePosixPath
import subprocess
import sys
import tarfile


LEFT_OUT = "node_modules"


def untracked_files(root: Path) -> list[str]:
    listing = subprocess.run(
        ["git", "-C", str(root), "ls-files", "--others", "-z"],
        check=True, capture_output=True,
    ).stdout.decode("utf-8")
    return sorted(
        path for path in listing.split("\0")
        if path and LEFT_OUT not in PurePosixPath(path).parts
    )


def tracked_files(root: Path) -> frozenset[str]:
    listing = subprocess.run(
        ["git", "-C", str(root), "ls-files", "-z"],
        check=True, capture_output=True,
    ).stdout.decode("utf-8")
    return frozenset(path for path in listing.split("\0") if path)


def sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1 << 20), b""):
            digest.update(block)
    return digest.hexdigest()


def pack(root: Path, archive: Path) -> str:
    files = untracked_files(root)
    if not files:
        raise ValueError("The checkout has no build outputs to pack.")
    with tarfile.open(archive, "w:gz", compresslevel=1, format=tarfile.PAX_FORMAT) as output:
        for path in files:
            source = root / path
            if source.is_symlink() or not source.is_file():
                raise ValueError(f"Build output is not a regular file: {path}")
            output.add(source, arcname=path, recursive=False)
    return sha256(archive)


def unpack(root: Path, archive: Path, expected_sha256: str) -> int:
    actual = sha256(archive)
    if actual != expected_sha256.strip().lower():
        raise ValueError(
            f"Build output archive SHA-256 {actual} does not match the building job's {expected_sha256}."
        )
    tracked = tracked_files(root)
    with tarfile.open(archive, "r:gz") as source:
        members = source.getmembers()
        for member in members:
            name = PurePosixPath(member.name)
            if not member.isfile():
                raise ValueError(f"Build output archive holds something other than a file: {member.name}")
            if name.is_absolute() or ".." in name.parts:
                raise ValueError(f"Build output archive path leaves the checkout: {member.name}")
            if member.name in tracked:
                raise ValueError(f"Build output archive would overwrite a tracked file: {member.name}")
        # The data filter also refuses absolute paths, parent references, links and device files.
        source.extractall(root, members=members, filter="data")
    return len(members)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n", 1)[0])
    commands = parser.add_subparsers(dest="command", required=True)
    pack_command = commands.add_parser("pack")
    pack_command.add_argument("archive", type=Path)
    pack_command.add_argument("--root", type=Path, default=Path.cwd())
    unpack_command = commands.add_parser("unpack")
    unpack_command.add_argument("archive", type=Path)
    unpack_command.add_argument("--sha256", required=True)
    unpack_command.add_argument("--root", type=Path, default=Path.cwd())
    args = parser.parse_args()
    try:
        if args.command == "pack":
            print(pack(args.root.resolve(), args.archive))
        else:
            count = unpack(args.root.resolve(), args.archive, args.sha256)
            print(f"Unpacked {count} build outputs.", file=sys.stderr)
    except (OSError, ValueError, tarfile.TarError, subprocess.CalledProcessError) as error:
        parser.error(str(error))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
