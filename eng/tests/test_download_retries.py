# Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
# SPDX-License-Identifier: MIT

from pathlib import Path
import re
import unittest


ROOT = Path(__file__).resolve().parents[2]
# GitHub's release downloads and dot.net have answered 504 for minutes at a time while other requests got through:
# every download keeps trying for over a minute and a half, as the .NET installs always have.
RETRY_POLICY = ("--retry 8", "--retry-delay 10", "--retry-all-errors")
SOURCES = (
    *sorted((ROOT / ".github" / "workflows").glob("*.yml")),
    *sorted((ROOT / "eng").glob("*.sh")),
    *sorted((ROOT / "src").glob("*/tools/*.sh")),
)
CURL = re.compile(r"(?:^|[\s;&|(])curl\s+-")


def commands(path: Path) -> list[tuple[int, str]]:
    """Returns each curl command with its continuation lines joined, and its line number."""
    found = []
    lines = path.read_text(encoding="utf-8").splitlines()
    index = 0
    while index < len(lines):
        if CURL.search(lines[index]):
            start = index
            command = lines[index]
            while command.rstrip().endswith("\\") and index + 1 < len(lines):
                index += 1
                command = command.rstrip()[:-1] + " " + lines[index].strip()
            found.append((start + 1, " ".join(command.split())))
        index += 1
    return found


class DownloadRetryTests(unittest.TestCase):
    def test_every_curl_download_retries_for_minutes(self):
        checked = 0
        for path in SOURCES:
            for line, command in commands(path):
                checked += 1
                with self.subTest(path=str(path.relative_to(ROOT)), line=line):
                    for option in RETRY_POLICY:
                        self.assertIn(option, command)
        self.assertGreaterEqual(checked, 7)

    def test_every_powershell_download_retries_for_minutes(self):
        checked = 0
        for path in SOURCES:
            text = path.read_text(encoding="utf-8")
            for match in re.finditer(r"Invoke-WebRequest[^\n`]*(?:`\n[^\n`]*)*", text):
                checked += 1
                with self.subTest(path=str(path.relative_to(ROOT))):
                    self.assertIn("-MaximumRetryCount 8", match.group(0))
                    self.assertIn("-RetryIntervalSec 10", match.group(0))
        self.assertGreaterEqual(checked, 1)

    def test_joins_continued_command_lines(self):
        path = ROOT / ".github" / "workflows" / "compiler-tests.yml"
        joined = [command for _, command in commands(path)]
        self.assertTrue(joined)
        self.assertTrue(all(command.endswith((".tar.gz", ".tar.xz")) for command in joined), joined)


if __name__ == "__main__":
    unittest.main()
