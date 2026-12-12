# Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
# SPDX-License-Identifier: MIT

import fnmatch
import importlib.util
import io
import os
from pathlib import Path
import re
import subprocess
import sys
import tarfile
import tempfile
import unittest


SCRIPT = Path(__file__).resolve().parents[1] / "share-build-outputs.py"
SPEC = importlib.util.spec_from_file_location("share_build_outputs", SCRIPT)
assert SPEC is not None and SPEC.loader is not None
SHARE = importlib.util.module_from_spec(SPEC)
sys.modules[SPEC.name] = SHARE
SPEC.loader.exec_module(SHARE)


def git(root: Path, *arguments: str) -> None:
    subprocess.run(["git", "-C", str(root), *arguments], check=True, capture_output=True)


def checkout(root: Path) -> Path:
    root.mkdir()
    git(root, "init", "-q")
    git(root, "config", "user.email", "test@example.com")
    git(root, "config", "user.name", "Test")
    (root / ".gitignore").write_text("bin/\nobj/\nnode_modules/\n")
    (root / "src").mkdir()
    (root / "src" / "Program.cs").write_text("class Program {}\n")
    git(root, "add", ".")
    git(root, "commit", "-q", "-m", "source")
    return root


def archive_with(path: Path, name: str, data: bytes = b"x", kind: bytes = tarfile.REGTYPE) -> None:
    with tarfile.open(path, "w:gz") as output:
        member = tarfile.TarInfo(name)
        member.type = kind
        if kind == tarfile.REGTYPE:
            member.size = len(data)
            output.addfile(member, io.BytesIO(data))
        else:
            member.linkname = "../../outside"
            output.addfile(member)


class ShareBuildOutputsTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.base = Path(self.temporary.name)
        self.built = checkout(self.base / "built")
        self.archive = self.base / "outputs.tgz"

    def build(self) -> None:
        (self.built / "src" / "bin" / "Release").mkdir(parents=True)
        (self.built / "src" / "bin" / "Release" / "Program.dll").write_bytes(b"\0assembly")
        tool = self.built / "src" / "bin" / "Release" / "apphost"
        tool.write_bytes(b"#!/bin/sh\n")
        tool.chmod(0o755)
        (self.built / "src" / "obj").mkdir()
        (self.built / "src" / "obj" / "project.assets.json").write_text("{}")
        (self.built / "generated.json").write_text("{}")
        (self.built / "node_modules" / "package").mkdir(parents=True)
        (self.built / "node_modules" / "package" / "index.js").write_text("")

    def test_round_trips_every_untracked_file_but_node_modules(self):
        self.build()
        digest = SHARE.pack(self.built, self.archive)
        target = checkout(self.base / "target")

        count = SHARE.unpack(target, self.archive, digest)

        self.assertEqual(4, count)
        self.assertEqual(
            ["generated.json", "src/bin/Release/Program.dll", "src/bin/Release/apphost", "src/obj/project.assets.json"],
            SHARE.untracked_files(target),
        )
        self.assertEqual(b"\0assembly", (target / "src" / "bin" / "Release" / "Program.dll").read_bytes())
        self.assertFalse((target / "node_modules").exists())
        if os.name == "posix":
            self.assertTrue(os.access(target / "src" / "bin" / "Release" / "apphost", os.X_OK))

    def test_packing_is_repeatable(self):
        self.build()
        first = SHARE.pack(self.built, self.archive)
        with tarfile.open(self.archive) as archive:
            names = archive.getnames()
        second_archive = self.base / "again.tgz"
        SHARE.pack(self.built, second_archive)
        with tarfile.open(second_archive) as archive:
            self.assertEqual(names, archive.getnames())
        self.assertEqual(sorted(names), names)
        self.assertEqual(64, len(first))

    def test_refuses_an_archive_whose_digest_differs(self):
        self.build()
        SHARE.pack(self.built, self.archive)
        target = checkout(self.base / "target")
        with self.assertRaisesRegex(ValueError, "does not match"):
            SHARE.unpack(target, self.archive, "0" * 64)
        self.assertEqual([], SHARE.untracked_files(target))

    def test_refuses_to_overwrite_a_tracked_file(self):
        archive_with(self.archive, "src/Program.cs", b"class Replaced {}")
        target = checkout(self.base / "target")
        with self.assertRaisesRegex(ValueError, "tracked file"):
            SHARE.unpack(target, self.archive, SHARE.sha256(self.archive))
        self.assertEqual("class Program {}\n", (target / "src" / "Program.cs").read_text())

    def test_refuses_paths_outside_the_checkout_and_links(self):
        target = checkout(self.base / "target")
        for name, kind, message in (
            ("../outside.dll", tarfile.REGTYPE, "leaves the checkout"),
            ("/tmp/outside.dll", tarfile.REGTYPE, "leaves the checkout"),
            ("src/bin/link", tarfile.SYMTYPE, "other than a file"),
            ("src/bin/hard", tarfile.LNKTYPE, "other than a file"),
        ):
            with self.subTest(name=name):
                archive_with(self.archive, name, kind=kind)
                with self.assertRaisesRegex(ValueError, message):
                    SHARE.unpack(target, self.archive, SHARE.sha256(self.archive))
        self.assertFalse((self.base / "outside.dll").exists())

    def test_refuses_to_pack_a_checkout_without_outputs(self):
        with self.assertRaisesRegex(ValueError, "no build outputs"):
            SHARE.pack(self.built, self.archive)

    @unittest.skipUnless(hasattr(os, "symlink") and os.name == "posix", "symbolic links need POSIX here")
    def test_refuses_to_pack_a_link(self):
        (self.built / "bin").mkdir()
        (self.built / "bin" / "link").symlink_to("/etc/hostname")
        with self.assertRaisesRegex(ValueError, "not a regular file"):
            SHARE.pack(self.built, self.archive)

    def test_command_line_prints_the_digest_it_checks(self):
        self.build()
        packed = subprocess.run(
            [sys.executable, str(SCRIPT), "pack", str(self.archive), "--root", str(self.built)],
            check=True, capture_output=True, text=True,
        )
        target = checkout(self.base / "target")
        unpacked = subprocess.run(
            [sys.executable, str(SCRIPT), "unpack", str(self.archive), "--root", str(target),
             "--sha256", packed.stdout.strip()],
            check=False, capture_output=True, text=True,
        )
        self.assertEqual(0, unpacked.returncode, unpacked.stderr)
        self.assertIn("Unpacked 4 build outputs.", unpacked.stderr)
        refused = subprocess.run(
            [sys.executable, str(SCRIPT), "unpack", str(self.archive), "--root", str(target), "--sha256", "f" * 64],
            check=False, capture_output=True, text=True,
        )
        self.assertNotEqual(0, refused.returncode)
        self.assertIn("does not match", refused.stderr)


class SharedBinariesArtifactTests(unittest.TestCase):
    def test_no_workflow_collects_the_shared_binaries_with_other_artifacts(self):
        workflows = Path(__file__).resolve().parents[2] / ".github" / "workflows"
        shared = (workflows / "compiler-tests.yml").read_text(encoding="utf-8")
        self.assertIn("name: binaries-${{ inputs.artifact-prefix }}", shared)
        prefixes = set()
        patterns = []
        for workflow in workflows.glob("*.yml"):
            text = workflow.read_text(encoding="utf-8")
            prefixes.update(re.findall(r"artifact-prefix: ([^\s]+)", text))
            patterns.extend(re.findall(r"pattern: ([^\s]+)", text))
        self.assertTrue(prefixes and patterns)
        for prefix in prefixes:
            for pattern in patterns:
                with self.subTest(prefix=prefix, pattern=pattern):
                    self.assertFalse(fnmatch.fnmatchcase(f"binaries-{prefix}", pattern))


if __name__ == "__main__":
    unittest.main()
