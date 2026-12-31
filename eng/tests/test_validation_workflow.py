# Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
# SPDX-License-Identifier: MIT

from pathlib import Path
import re
import unittest


WORKFLOWS = Path(__file__).resolve().parents[2] / ".github" / "workflows"
SHARED = "uses: ./.github/workflows/compiler-tests.yml"


def jobs(name: str) -> dict[str, str]:
    workflow = (WORKFLOWS / name).read_text(encoding="utf-8")
    return dict(re.findall(r"^  ([\w-]+):\n((?:(?:    .*)?\n)+)", workflow[workflow.index("\njobs:\n"):], re.M))


class ValidationWorkflowTests(unittest.TestCase):
    def setUp(self):
        self.jobs = jobs("validation.yml")
        self.lanes = {name: body for name, body in self.jobs.items() if SHARED in body and name != "binaries"}

    def test_every_lane_tests_the_binaries_of_one_build(self):
        self.assertGreater(len(self.lanes), 1)
        for name, body in self.lanes.items():
            with self.subTest(name):
                self.assertIn("    needs: binaries\n", body)
                self.assertIn("      binaries: compiler-test-binaries-validation\n", body)
        build = self.jobs["binaries"]
        self.assertIn("      build-only: true\n", build)
        self.assertIn("      artifact-prefix: validation\n", build)
        self.assertNotIn("      binaries:", build)

    def test_the_lanes_and_the_build_test_the_same_source(self):
        for name, body in {**self.lanes, "binaries": self.jobs["binaries"]}.items():
            with self.subTest(name):
                self.assertIn("      ref: ${{ inputs.ref }}\n", body)

    def test_what_changes_the_build_is_given_to_no_lane(self):
        """The shared build has the default of each input that its build job reads."""
        build = jobs("compiler-tests.yml")["build"]
        read = set(re.findall(r"(?<![\w-])inputs\.([\w-]+)", build)) - {"ref", "binaries", "artifact-prefix"}
        self.assertEqual({"companions", "corpus-profile"}, read)
        for name, body in {**self.lanes, "binaries": self.jobs["binaries"]}.items():
            for given in read:
                with self.subTest(name, input=given):
                    self.assertNotIn(f"      {given}:", body)

    def test_the_receipt_needs_every_other_job(self):
        """The build too: a lane does not run when it fails, and the receipt then is not written."""
        needs = re.search(r"needs: \[([^\]]+)\]", self.jobs["qualification"])[1].split(", ")
        self.assertEqual(set(self.jobs) - {"qualification", "binaries"}, set(needs))
        self.assertNotIn("if:", self.jobs["qualification"].split("steps:")[0])
        for lane in self.lanes.values():
            self.assertNotIn("    if:", lane)

    def test_the_shards_run_without_a_build_only_when_they_are_given_binaries(self):
        shared = jobs("compiler-tests.yml")
        self.assertIn("    if: inputs.binaries == ''\n", shared["build"])
        self.assertIn("(needs.build.result == 'success' || (needs.build.result == 'skipped' && inputs.binaries != ''))",
                      shared["shard"])
        self.assertIn("!inputs.build-only", shared["shard"])
        self.assertIn("name: ${{ inputs.binaries || format('compiler-test-binaries-{0}', inputs.artifact-prefix) }}",
                      shared["shard"])


if __name__ == "__main__":
    unittest.main()
