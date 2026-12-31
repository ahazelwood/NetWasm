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
    def test_a_branch_round_shares_its_group_with_the_job_that_ends_it(self):
        for name in ("coverage", "validation"):
            with self.subTest(name):
                self.assertIn(
                    f"concurrency:\n  group: {name}-${{{{ inputs.branch-round && github.ref || github.run_id }}}}\n"
                    "  cancel-in-progress: true\n", read(f"{name}.yml"))
        end = jobs("ci.yml")["end-older-rounds"]
        self.assertIn("round: [coverage, validation]\n", end)
        self.assertIn("      group: ${{ matrix.round }}-${{ github.ref }}\n      cancel-in-progress: true\n", end)

    def test_only_a_push_to_a_validate_branch_starts_rounds_and_only_after_ci(self):
        validate = "github.event_name == 'push' && startsWith(github.ref, 'refs/heads/validate/')"
        ci = jobs("ci.yml")
        self.assertIn(f"    if: {validate}\n", ci["end-older-rounds"])
        start = ci["start-rounds"]
        self.assertIn("    needs: [ci, end-older-rounds]\n", start)
        self.assertIn("needs.ci.result == 'success' && needs.end-older-rounds.result == 'success' &&", start)
        self.assertIn(validate, start)
        self.assertIn('-f ref="$GITHUB_SHA" -F branch-round=true', start)
        for name in ("coverage.yml", "validation.yml"):
            with self.subTest(name):
                self.assertNotIn("  push:\n", read(name))
                self.assertRegex(read(name), r"      branch-round:\n(?:        .*\n)+        default: false\n")

    def test_only_the_job_that_starts_rounds_may_start_workflows(self):
        self.assertEqual(1, read("ci.yml").count("actions: write"))
        self.assertIn("    permissions:\n      actions: write\n", jobs("ci.yml")["start-rounds"])

    def test_a_release_calls_the_rounds_as_no_branch_round(self):
        self.assertNotIn("branch-round", read("release.yml"))


if __name__ == "__main__":
    unittest.main()
