# Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
# SPDX-License-Identifier: MIT

from pathlib import Path
import re
import unittest


WORKFLOWS = Path(__file__).resolve().parents[2] / ".github" / "workflows"


def read(name: str) -> str:
    return (WORKFLOWS / name).read_text(encoding="utf-8")


def jobs(name: str) -> dict[str, str]:
    workflow = read(name)
    return dict(re.findall(r"^  ([\w-]+):\n((?:(?:    .*)?\n)+)", workflow[workflow.index("\njobs:\n"):] + "\n", re.M))


class QualificationRoundTests(unittest.TestCase):
    def test_a_push_cancels_only_the_round_of_its_own_branch_and_workflow(self):
        for name in ("coverage", "validation"):
            with self.subTest(name):
                self.assertIn(
                    f"concurrency:\n  group: {name}-${{{{ github.event_name == 'push' && "
                    "startsWith(github.ref, 'refs/heads/validate/') && github.ref || github.run_id }}\n"
                    "  cancel-in-progress: true\n", read(f"{name}.yml"))


if __name__ == "__main__":
    unittest.main()
