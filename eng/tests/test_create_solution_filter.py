# Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
# SPDX-License-Identifier: MIT

import json
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "eng" / "create-solution-filter.py"
SOLUTION = ROOT / "NetWasm.slnx"
COMPILER_TESTS = "tests/NetWasm.Compiler.Tests/NetWasm.Compiler.Tests.csproj"
RUNTIME_PACK_TESTS = "tests/NetWasm.Runtime.Pack.Tests/NetWasm.Runtime.Pack.Tests.csproj"
PROJECT = r"tests/[\w./]+\.csproj"


def run_script(solution: Path, output: Path, *without: str) -> subprocess.CompletedProcess[str]:
    return subprocess.run([sys.executable, str(SCRIPT), str(solution), str(output), "--without", *without],
                          capture_output=True, text=True, check=False)


class SolutionFilterTests(unittest.TestCase):
    def test_leaves_out_what_it_is_told_to_and_nothing_else(self):
        listed = re.findall(r'<Project Path="([^"]+)"', SOLUTION.read_text(encoding="utf-8"))
        with tempfile.TemporaryDirectory() as directory:
            output = Path(directory) / "some.slnf"
            result = run_script(SOLUTION, output, COMPILER_TESTS)
            self.assertEqual(0, result.returncode, result.stderr)
            solution = json.loads(output.read_text(encoding="utf-8"))["solution"]
        self.assertEqual(SOLUTION, Path(solution["path"]))
        self.assertIn(COMPILER_TESTS, listed)
        self.assertEqual([path for path in listed if path != COMPILER_TESTS], solution["projects"])

    def test_refuses_a_project_the_solution_does_not_name(self):
        with tempfile.TemporaryDirectory() as directory:
            output = Path(directory) / "some.slnf"
            result = run_script(SOLUTION, output, COMPILER_TESTS, "tests/Renamed/Renamed.csproj")
            self.assertNotEqual(0, result.returncode)
            self.assertIn("does not name tests/Renamed/Renamed.csproj", result.stderr)
            self.assertFalse(output.exists())

    def test_refuses_to_leave_out_every_project(self):
        with tempfile.TemporaryDirectory() as directory:
            solution = Path(directory) / "Only.slnx"
            solution.write_text('<Solution><Project Path="tests/A/A.csproj" /></Solution>', encoding="utf-8")
            result = run_script(solution, Path(directory) / "some.slnf", "tests/A/A.csproj")
            self.assertNotEqual(0, result.returncode)
            self.assertIn("names no other project", result.stderr)


class WorkflowTests(unittest.TestCase):
    """A project the remaining projects' job leaves out has to be tested by another job, or CI tests it nowhere."""

    def setUp(self) -> None:
        self.ci = (ROOT / ".github" / "workflows" / "ci.yml").read_text(encoding="utf-8")

    def test_another_job_tests_every_project_that_is_left_out(self):
        left_out = re.search(r"create-solution-filter\.py .*?--without((?:\s+\\\n\s+tests/\S+)+)", self.ci)
        companions = re.search(rf"^      companions: >-\n((?:        {PROJECT}\n)+)", self.ci, re.M)
        self.assertIsNotNone(left_out)
        self.assertIsNotNone(companions)
        self.assertEqual(sorted(re.findall(PROJECT, left_out.group(1))),
                         sorted([COMPILER_TESTS, RUNTIME_PACK_TESTS, *re.findall(PROJECT, companions.group(1))]))

    def test_the_runtime_pack_lane_builds_and_tests_its_project(self):
        lane = self.ci[self.ci.index('== runtime-pack ]]; then'):self.ci.index("create-solution-filter.py")]
        self.assertIn(f"project={RUNTIME_PACK_TESTS}", lane)
        self.assertIn('dotnet build "$project"', lane)
        self.assertIn('dotnet test "$project"', lane)

    def test_the_companions_job_builds_and_tests_what_it_is_given(self):
        workflow = (ROOT / ".github" / "workflows" / "compiler-tests.yml").read_text(encoding="utf-8")
        self.assertIn('for companion in $COMPANIONS; do\n            progress "Build $(basename "$companion" .csproj)"\n'
                      '            dotnet restore "$companion"', workflow)
        self.assertIn('read -ra companions <<< "$COMPANIONS"\n'
                      '          python3 eng/run-companion-tests.py "$RUNNER_TEMP/companion-tests" "${companions[@]}"\n', workflow)
        self.assertEqual(2, workflow.count("COMPANIONS: ${{ inputs.companions }}"))

    def test_the_jobs_that_test_the_projects_analyze_them(self):
        """One job builds every project but four with the analyzers on; whatever else builds them may leave them off."""
        jobs = dict(re.findall(r"^  ([\w-]+):\n((?:(?:    .*)?\n)+)", self.ci, re.M))
        self.assertEqual({"package", "host-tools", "host-tools-repeat"},
                         {name for name, body in jobs.items() if "RunAnalyzers: false" in body})
        self.assertEqual(3, self.ci.count("RunAnalyzers: false"))
        self.assertEqual(2, self.ci.count("RunAnalyzers=false dotnet build "))
        self.assertEqual(5, self.ci.count("RunAnalyzers"))
        remaining = self.ci[self.ci.index('projects="$RUNNER_TEMP/remaining.slnf"'):self.ci.index("\n  compiler:\n")]
        self.assertIn('dotnet build "$projects" -c Release', remaining)
        self.assertNotIn("RunAnalyzers", remaining)
        # The four it leaves out are analyzed where they are built, whatever that job says of the rest.
        left_out = set(re.findall(r"^ +(tests/\S+\.csproj)", remaining, re.M))
        self.assertEqual(4, len(left_out))
        self.assertEqual(left_out, {
            path.relative_to(ROOT).as_posix() for folder in ("src", "tests", "tools") for path in (ROOT / folder).glob("**/*.csproj")
            if "<RunAnalyzers>true</RunAnalyzers>" in path.read_text(encoding="utf-8-sig")})
        workflow = (ROOT / ".github" / "workflows" / "compiler-tests.yml").read_text(encoding="utf-8")
        self.assertEqual(1, workflow.count("RunAnalyzers"))
        build = workflow[workflow.index("- name: Build compiler test binaries"):workflow.index("- name: Pack compiler test binaries")]
        self.assertIn("          RunAnalyzers: false\n", build)
        self.assertNotIn("RunAnalyzers", (ROOT / ".github" / "workflows" / "release.yml").read_text(encoding="utf-8"))
        for properties in ("Directory.Build.props", "src/Directory.Build.props", "tests/Directory.Build.props"):
            self.assertNotIn("RunAnalyzers", (ROOT / properties).read_text(encoding="utf-8"))

    def test_each_change_repeats_the_linux_host_tools_and_a_release_needs_every_systems(self):
        validation = (ROOT / ".github" / "workflows" / "validation.yml").read_text(encoding="utf-8")

        def hosts(workflow: str, name: str) -> set[tuple[str, str]]:
            job = re.search(rf"^  {name}:\n((?:(?:    .*)?\n)+)", workflow, re.M).group(1)
            return set(re.findall(r"- runner: (\S+)\n +rid: (\S+)", job))

        built = hosts(self.ci, "host-tools")
        self.assertEqual({host for host in built if host[1].startswith("linux-")}, hosts(self.ci, "host-tools-repeat"))
        self.assertEqual(built, {host for host in hosts(validation, "host-tools-repeat") if host[1] != "osx-arm64"})
        # A release reads the receipt, or the run as a whole.
        receipt = validation[validation.index("  qualification:\n"):]
        self.assertIn("host-tools-repeat", re.search(r"needs: \[(.*)\]", receipt).group(1))

    def test_only_ci_takes_kept_libraries_and_every_job_names_them_alike(self):
        workflows = {path.name: path.read_text(encoding="utf-8") for path in (ROOT / ".github" / "workflows").glob("*.yml")}
        found = {name: [step for step in re.findall(r"^      - (.+\n(?:(?:        .*)?\n)+)", text, re.M) if "actions/cache" in step]
                 for name, text in workflows.items()}
        self.assertEqual(8, sum(text.count("actions/cache") for text in workflows.values()))
        # What decides which libraries are built, and from what, is in the key. No other key may match.
        kept = {
            "emscripten-libraries": ("eng/toolchain.json", "eng/prepare-emscripten-system-libraries.sh",
                                     "src/NetWasm.Runtime.Pack/runtime/runtime-policy.json"),
            "native-libraries": ("eng/toolchain.json", "eng/build-app-native-libraries.sh", "eng/build-crypto-native.sh",
                                 "eng/build-compression-native.sh", "src/native/**"),
        }
        for prefix, inputs in kept.items():
            with self.subTest(prefix):
                cached = {name: [step for step in steps if f"\n            {prefix}-${{{{ runner.os }}}}" in step]
                          for name, steps in found.items()}
                self.assertEqual({"ci.yml": 3, "compiler-tests.yml": 1},
                                 {name: len(steps) for name, steps in cached.items() if steps})
                steps = [step for of_file in cached.values() for step in of_file]
                for step in steps:
                    # A release calls Validation, and Validation the compiler tests: github.workflow names the first of them.
                    self.assertRegex(step, r"\n        if: github\.workflow == 'CI'")
                    self.assertRegex(step, r"uses: actions/cache/(restore|save)@[0-9a-f]{40} # v")
                self.assertEqual(1, sum("actions/cache/save@" in step for step in steps))
                self.assertEqual(1, len({step[step.index("          path: "):].strip() for step in steps}))
                for name in inputs:
                    self.assertTrue(list(ROOT.glob(name)), name)
                    self.assertIn(f"'{name}'", steps[0])
                self.assertNotIn("restore-keys", "".join(steps))

    def test_an_installation_that_may_fail_is_tried_again_by_a_step_that_may_not(self):
        steps = re.findall(r"^      - (.+\n(?:(?:        .*)?\n)+)", self.ci, re.M)
        lenient = [index for index, step in enumerate(steps)
                   if "continue-on-error" in step and "actions/setup-" in step]
        self.assertEqual(2, len(lenient))
        for index in lenient:
            self.assertIn("id: dotnet\n", steps[index])
            self.assertIn("if: steps.dotnet.outcome == 'failure'\n", steps[index + 1])
            for step in steps[index:index + 2]:
                self.assertIn("uses: actions/setup-dotnet@", step)


if __name__ == "__main__":
    unittest.main()
