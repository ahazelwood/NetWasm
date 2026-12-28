# Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
# SPDX-License-Identifier: MIT

import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import textwrap
import unittest


SCRIPT = Path(__file__).resolve().parents[1] / "run-compiler-tests-sharded.py"
SPEC = importlib.util.spec_from_file_location("run_compiler_tests_sharded", SCRIPT)
assert SPEC is not None and SPEC.loader is not None
RUNNER = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(RUNNER)


class ShardedCompilerTestRunnerTests(unittest.TestCase):
    def test_shard_count_defaults_to_one_per_logical_cpu_and_allows_override(self):
        cpus = os.cpu_count() or 1
        expected = min(cpus, 100)

        # As many as the CPUs, but no more than the memory holds at MEMORY_PER_SHARD each.
        self.assertEqual(expected, RUNNER.resolve_shard_count(100, memory=1024 * RUNNER.MEMORY_PER_SHARD))
        self.assertEqual(min(cpus, 2), RUNNER.resolve_shard_count(100, memory=2 * RUNNER.MEMORY_PER_SHARD))
        self.assertEqual(1, RUNNER.resolve_shard_count(100, memory=RUNNER.MEMORY_PER_SHARD // 2))
        self.assertEqual(3, RUNNER.resolve_shard_count(100, "3"))
        self.assertEqual(2, RUNNER.resolve_shard_count(2, "20"))
        with self.assertRaisesRegex(ValueError, "positive integer"):
            RUNNER.resolve_shard_count(100, "0")
        with self.assertRaisesRegex(ValueError, "positive integer"):
            RUNNER.resolve_shard_count(100, "many")

    def test_runs_every_class_once_with_isolated_process_state(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            source = self.create_source(root)
            dotnet = self.create_fake_dotnet(root)
            results = root / "results"

            completed = subprocess.run(
                [
                    sys.executable,
                    str(SCRIPT),
                    "--source",
                    str(source),
                    "--results-directory",
                    str(results),
                    "--dotnet",
                    str(dotnet),
                    "--shard-count",
                    "2",
                ],
                capture_output=True,
                text=True,
                check=False,
            )

            self.assertEqual(0, completed.returncode, completed.stdout + completed.stderr)
            summary = json.loads((results / "summary.json").read_text(encoding="utf-8"))
            self.assertEqual(2, summary["shardCount"])
            self.assertEqual(5, summary["discoveredMethods"])
            self.assertEqual(5, summary["discoveredCases"])
            invocations = [
                json.loads(path.read_text(encoding="utf-8"))
                for path in sorted(results.glob("shard-*/test-results/invocation.json"))
            ]
            self.assertEqual(2, len(invocations))
            for invocation in invocations:
                self.assertEqual(["xUnit.MaxParallelThreads=1"], invocation["runSettings"])
            selected = "|".join(item["filter"] for item in invocations)
            for name in (
                "AlphaTests.First",
                "AlphaTests.Second",
                "BetaTests.Run",
                "GammaTests.Run",
                "DeltaTests.Run",
            ):
                self.assertEqual(1, selected.count(name))
            self.assertEqual(2, len({item["tmpdir"] for item in invocations}))
            self.assertEqual(2, len({item["receipts"] for item in invocations}))
            self.assertEqual(
                {"Release"},
                {item["buildConfiguration"] for item in invocations},
            )
            self.assertEqual(
                {str(source.resolve())},
                {item["repositoryRoot"] for item in invocations},
            )
            self.assertEqual(
                {str((results / "native-dependencies").resolve())},
                {item["dependencyRoot"] for item in invocations},
            )

    # A filter selects the tests the shards run, as dotnet test's --filter would; each shard is one test process by
    # design, so it tells the project's one-process guard (NWTEST001) so.
    def test_runs_only_the_filters_tests_each_shard_as_one_process(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            source = self.create_source(root)
            dotnet = self.create_fake_dotnet(root)
            results = root / "results"

            completed = subprocess.run(
                [
                    sys.executable, str(SCRIPT),
                    "--source", str(source),
                    "--results-directory", str(results),
                    "--dotnet", str(dotnet),
                    "--shard-count", "2",
                    "--filter", "FullyQualifiedName~.AlphaTests.",
                ],
                capture_output=True, text=True, check=False,
            )

            self.assertEqual(0, completed.returncode, completed.stdout + completed.stderr)
            # Without --no-build it builds the test project first.
            self.assertTrue((source / "built").is_file())
            listing = json.loads((source / "listing.json").read_text(encoding="utf-8"))
            self.assertEqual("FullyQualifiedName~.AlphaTests.", listing["filter"])
            self.assertTrue(listing["oneProcess"])
            summary = json.loads((results / "summary.json").read_text(encoding="utf-8"))
            self.assertEqual(2, summary["discoveredMethods"])
            invocations = [
                json.loads(path.read_text(encoding="utf-8"))
                for path in sorted(results.glob("shard-*/test-results/invocation.json"))
            ]
            self.assertTrue(invocations)
            self.assertTrue(all(item["oneProcess"] for item in invocations))
            selected = "|".join(item["filter"] for item in invocations)
            for name in ("BetaTests", "GammaTests", "DeltaTests"):
                self.assertNotIn(name, selected)

    def test_runs_only_the_listed_classes_and_rejects_a_stale_list(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            source = self.create_source(root)
            dotnet = self.create_fake_dotnet(root)
            classes = root / "pr-tier.txt"
            classes.write_text(
                "# The pull request tier.\n"
                "NetWasm.Compiler.Tests.AlphaTests\n"
                "NetWasm.Compiler.Tests.GammaTests\n",
                encoding="utf-8",
            )

            def run(results: Path) -> subprocess.CompletedProcess[str]:
                return subprocess.run(
                    [
                        sys.executable, str(SCRIPT),
                        "--source", str(source),
                        "--results-directory", str(results),
                        "--dotnet", str(dotnet),
                        "--shard-count", "2",
                        "--classes", str(classes),
                    ],
                    capture_output=True, text=True, check=False,
                )

            completed = run(root / "results")
            self.assertEqual(0, completed.returncode, completed.stdout + completed.stderr)
            summary = json.loads((root / "results" / "summary.json").read_text(encoding="utf-8"))
            # AlphaTests.First, AlphaTests.Second and GammaTests.Run, one case each.
            self.assertEqual(3, summary["discoveredMethods"])
            self.assertEqual(3, summary["discoveredCases"])
            selected = "|".join(
                json.loads(path.read_text(encoding="utf-8"))["filter"]
                for path in sorted((root / "results").glob("shard-*/test-results/invocation.json"))
            )
            for name in ("AlphaTests.First", "AlphaTests.Second", "GammaTests.Run"):
                self.assertEqual(1, selected.count(name))
            for name in ("BetaTests", "DeltaTests"):
                self.assertNotIn(name, selected)

            classes.write_text("NetWasm.Compiler.Tests.RenamedTests\n", encoding="utf-8")
            stale = run(root / "stale")
            self.assertNotEqual(0, stale.returncode)
            self.assertIn("names classes with no discovered tests", stale.stderr)

    # The pull request tier's history leaves out the other classes, which would all fall back to an average, so a
    # run of the whole suite is planned from the full history, and a run of the listed classes from the tier's own.
    def test_plans_each_run_from_the_history_that_records_its_classes(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            source = self.create_source(root)
            dotnet = self.create_fake_dotnet(root)
            eng = source / "eng"
            classes = root / "pr-tier.txt"
            classes.write_text(
                "NetWasm.Compiler.Tests.AlphaTests\nNetWasm.Compiler.Tests.GammaTests\n",
                encoding="utf-8",
            )

            (eng / "compiler-test-durations.json").unlink()
            whole = self.run_script(source, root / "whole", dotnet)
            self.assertEqual(0, whole.returncode, whole.stdout + whole.stderr)
            self.assertIn("from 5 methods", whole.stdout)
            self.assertIn("(0 methods use discovered-case timing fallback)", whole.stdout)

            self.create_source(root / "tier")
            source = root / "tier" / "source"
            (source / "eng" / "compiler-test-full-durations.json").unlink()
            tier = self.run_script(source, root / "tier-results", dotnet, "--classes", str(classes))
            self.assertEqual(0, tier.returncode, tier.stdout + tier.stderr)
            self.assertIn("from 3 methods", tier.stdout)
            self.assertIn("(0 methods use discovered-case timing fallback)", tier.stdout)

    # The full history is checked in, so a run without it is a broken checkout: it stops before any shard starts and
    # names the file rather than planning the suite from guesses.
    def test_rejects_a_missing_empty_or_malformed_full_history(self):
        for name, content, message in (
            ("missing", None, "Cannot read compiler-test timing history"),
            ("empty", "", "Cannot read compiler-test timing history"),
            ("truncated", "{", "Cannot read compiler-test timing history"),
            ("not UTF-8", b"\xff\xfe{", "Cannot read compiler-test timing history"),
            ("not an object", "[]", "unsupported schema"),
            ("old schema", json.dumps({"schemaVersion": 2, "methods": {}, "cases": {}}), "unsupported schema"),
            ("no methods", json.dumps({"schemaVersion": 3, "cases": {}}), "no method map"),
            ("invalid method", json.dumps({"schemaVersion": 3, "methods": {
                "NetWasm.Compiler.Tests.AlphaTests.First": {"cases": 1, "durationSeconds": -1.0},
            }, "cases": {}}), "Invalid timing history"),
        ):
            with self.subTest(name=name), tempfile.TemporaryDirectory() as temporary:
                root = Path(temporary)
                source = self.create_source(root)
                dotnet = self.create_fake_dotnet(root)
                history = source / "eng" / "compiler-test-full-durations.json"
                if content is None:
                    history.unlink()
                elif isinstance(content, bytes):
                    history.write_bytes(content)
                else:
                    history.write_text(content, encoding="utf-8")
                results = root / "results"

                completed = self.run_script(source, results, dotnet)

                self.assertEqual(2, completed.returncode, completed.stdout + completed.stderr)
                self.assertIn(message, completed.stderr)
                if content is None:
                    self.assertIn("compiler-test-full-durations.json", completed.stderr)
                self.assertFalse(list(results.glob("shard-*")))

    # Classes new to the repository have no history yet: every case weighs the same, and the run says so.
    def test_a_full_history_of_other_methods_weighs_every_case_equally(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            source = self.create_source(root)
            dotnet = self.create_fake_dotnet(root)
            (source / "eng" / "compiler-test-full-durations.json").write_text(json.dumps({
                "schemaVersion": 3,
                "methods": {"NetWasm.Compiler.Tests.RemovedTests.Run": {"cases": 1, "durationSeconds": 1.0}},
                "cases": {},
            }), encoding="utf-8")

            completed = self.run_script(source, root / "results", dotnet)

            self.assertEqual(0, completed.returncode, completed.stdout + completed.stderr)
            self.assertIn("(5 methods use discovered-case timing fallback)", completed.stdout)

    @staticmethod
    def run_script(source: Path, results: Path, dotnet: Path, *arguments: str) -> subprocess.CompletedProcess[str]:
        return subprocess.run(
            [
                sys.executable, str(SCRIPT),
                "--source", str(source),
                "--results-directory", str(results),
                "--dotnet", str(dotnet),
                "--shard-count", "2",
                *arguments,
            ],
            capture_output=True, text=True, check=False,
        )

    def test_waits_for_all_shards_and_reports_a_failure(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            source = self.create_source(root)
            dotnet = self.create_fake_dotnet(root)
            results = root / "results"
            environment = os.environ.copy()
            environment["FAIL_CLASS"] = "BetaTests"

            completed = subprocess.run(
                [
                    sys.executable,
                    str(SCRIPT),
                    "--source",
                    str(source),
                    "--results-directory",
                    str(results),
                    "--dotnet",
                    str(dotnet),
                    "--shard-count",
                    "2",
                ],
                env=environment,
                capture_output=True,
                text=True,
                check=False,
            )

            self.assertEqual(1, completed.returncode)
            summary = json.loads((results / "summary.json").read_text(encoding="utf-8"))
            self.assertEqual(2, len(summary["shards"]))
            self.assertEqual(1, sum(item["exitCode"] != 0 for item in summary["shards"]))
            self.assertIn("simulated compiler-test failure", completed.stderr)

    def test_fails_a_shard_whose_results_lack_a_test_its_plan_selects(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            source = self.create_source(root)
            dotnet = self.create_fake_dotnet(root)
            results = root / "results"
            environment = os.environ.copy()
            environment["SKIP_RESULT"] = "NetWasm.Compiler.Tests.GammaTests.Run"

            completed = subprocess.run(
                [
                    sys.executable,
                    str(SCRIPT),
                    "--source",
                    str(source),
                    "--results-directory",
                    str(results),
                    "--dotnet",
                    str(dotnet),
                    "--shard-count",
                    "2",
                ],
                env=environment,
                capture_output=True,
                text=True,
                check=False,
            )

            self.assertEqual(1, completed.returncode)
            summary = json.loads((results / "summary.json").read_text(encoding="utf-8"))
            self.assertEqual(1, sum(item["exitCode"] != 0 for item in summary["shards"]))
            self.assertIn("The shard did not run 1 of the tests its filter selects", completed.stderr)
            self.assertIn("NetWasm.Compiler.Tests.GammaTests.Run", completed.stderr)

    def test_merges_the_passing_shards_coverage_when_a_shard_writes_none(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            source = self.create_source(root)
            dotnet = self.create_fake_dotnet(root)
            results = root / "results"
            coverage = root / "coverage.json"
            coverage.write_text(
                json.dumps(self.coverage_report(5, 3)),
                encoding="utf-8",
            )
            environment = os.environ.copy()
            environment["FAIL_CLASS"] = "BetaTests"

            completed = subprocess.run(
                [
                    sys.executable,
                    str(SCRIPT),
                    "--source",
                    str(source),
                    "--results-directory",
                    str(results),
                    "--coverage-output",
                    str(coverage),
                    "--dotnet",
                    str(dotnet),
                    "--shard-count",
                    "2",
                ],
                env=environment,
                capture_output=True,
                text=True,
                check=False,
            )

            self.assertEqual(1, completed.returncode, completed.stdout + completed.stderr)
            self.assertIn("wrote no coverage report", completed.stderr)
            merged = json.loads(coverage.read_text(encoding="utf-8"))
            self.assertEqual(6, merged["Compiler.dll"]["Compiler.cs"]["Compiler"]["Run"]["Lines"]["10"])

    def test_collects_isolated_coverage_and_merges_it_with_existing_coverage(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            source = self.create_source(root)
            dotnet = self.create_fake_dotnet(root)
            results = root / "results"
            coverage = root / "coverage.json"
            coverage.write_text(
                json.dumps(self.coverage_report(5, 3)),
                encoding="utf-8",
            )

            completed = subprocess.run(
                [
                    sys.executable,
                    str(SCRIPT),
                    "--source",
                    str(source),
                    "--results-directory",
                    str(results),
                    "--coverage-output",
                    str(coverage),
                    "--dotnet",
                    str(dotnet),
                    "--shard-count",
                    "2",
                ],
                capture_output=True,
                text=True,
                check=False,
            )

            self.assertEqual(0, completed.returncode, completed.stdout + completed.stderr)
            merged = json.loads(coverage.read_text(encoding="utf-8"))
            method = merged["Compiler.dll"]["Compiler.cs"]["Compiler"]["Run"]
            self.assertEqual(7, method["Lines"]["10"])
            self.assertEqual(5, method["Branches"][0]["Hits"])
            invocations = [
                json.loads(path.read_text(encoding="utf-8"))
                for path in sorted(results.glob("shard-*/test-results/invocation.json"))
            ]
            self.assertEqual(2, len(invocations))
            self.assertTrue(all(item["coverage"] for item in invocations))
            self.assertTrue(all(item["shutdownTimeout"] == "60000" for item in invocations))
            self.assertEqual(2, len({item["outputPath"] for item in invocations}))
            self.assertTrue(
                all(not Path(item["outputPath"]).exists() for item in invocations)
            )

    @staticmethod
    def create_source(root: Path) -> Path:
        source = root / "source"
        eng = source / "eng"
        eng.mkdir(parents=True)
        for name in ("create-compiler-test-shard-filter.py", "check-compiler-test-shard.py", "merge-coverlet-reports.py"):
            shutil.copy2(SCRIPT.parent / name, eng / name)
        methods = {
            f"NetWasm.Compiler.Tests.{class_name}Tests.{method_name}": {
                "cases": count,
                "durationSeconds": float(duration),
            }
            for class_name, method_name, count, duration in (
                ("Alpha", "First", 1, 6),
                ("Alpha", "Second", 1, 4),
                ("Beta", "Run", 1, 6),
                ("Gamma", "Run", 1, 2),
                ("Delta", "Run", 1, 1),
            )
        }
        # As in the repository: the pull request tier's history records only its classes, the full history all.
        pull_request_tier = {
            name: timing for name, timing in methods.items()
            if ".AlphaTests." in name or ".GammaTests." in name
        }
        (eng / "compiler-test-durations.json").write_text(
            json.dumps({"schemaVersion": 3, "methods": pull_request_tier, "cases": {}}),
            encoding="utf-8",
        )
        (eng / "compiler-test-full-durations.json").write_text(
            json.dumps({"schemaVersion": 3, "methods": methods, "cases": {}}),
            encoding="utf-8",
        )
        output = (
            source
            / "tests"
            / "NetWasm.Compiler.Tests"
            / "bin"
            / "Release"
            / "net10.0"
        )
        output.mkdir(parents=True)
        (output / "NetWasm.Compiler.Tests.dll").write_bytes(b"test assembly")
        (output / "NetWasm.Compiler.Tests.runtimeconfig.json").write_text(
            "{}",
            encoding="utf-8",
        )
        return source

    @staticmethod
    def coverage_report(line_hits: int, branch_hits: int) -> dict[str, object]:
        return {
            "Compiler.dll": {
                "Compiler.cs": {
                    "Compiler": {
                        "Run": {
                            "Lines": {"10": line_hits},
                            "Branches": [
                                {
                                    "Line": 10,
                                    "Offset": 1,
                                    "EndOffset": 2,
                                    "Path": 0,
                                    "Ordinal": 0,
                                    "Hits": branch_hits,
                                }
                            ],
                        }
                    }
                }
            }
        }

    @staticmethod
    def create_fake_dotnet(root: Path) -> Path:
        script = root / "fake-dotnet.py"
        script.write_text(
            "#!" + sys.executable + "\n" + textwrap.dedent(
                """
                import json
                import os
                from pathlib import Path
                import sys
                import time

                arguments = sys.argv[1:]
                if arguments[0] == "build":
                    Path("built").write_text("Release", encoding="utf-8")
                    raise SystemExit(0)
                if "--list-tests" in arguments:
                    listed = [
                        "NetWasm.Compiler.Tests.AlphaTests.First",
                        "NetWasm.Compiler.Tests.AlphaTests.Second(value: 1)",
                        "NetWasm.Compiler.Tests.BetaTests.Run",
                        "NetWasm.Compiler.Tests.GammaTests.Run",
                        "NetWasm.Compiler.Tests.DeltaTests.Run",
                    ]
                    # The listing always excludes Category=Performance, as every shard's filter does; none of these
                    # tests has it. A requested filter of the form FullyQualifiedName~.Name. comes before it, in
                    # parentheses, and keeps the tests that contain the name.
                    listing_filter = arguments[arguments.index("--filter") + 1]
                    exclusion = "Category!=Performance"
                    if listing_filter == exclusion:
                        selected = None
                    elif listing_filter.startswith("(") and listing_filter.endswith(")&" + exclusion):
                        selected = listing_filter[1:-len(")&" + exclusion)]
                    else:
                        print("unexpected listing filter " + listing_filter)
                        raise SystemExit(9)
                    Path("listing.json").write_text(json.dumps({
                        "filter": selected,
                        "oneProcess": "-p:NetWasmTestsInOneProcess=true" in arguments,
                    }), encoding="utf-8")
                    print("The following Tests are available:")
                    for name in listed:
                        if selected is None or selected.split("~", 1)[1] in name:
                            print("    " + name)
                    raise SystemExit(0)

                import xml.etree.ElementTree as ElementTree
                settings = ElementTree.parse(arguments[arguments.index("--settings") + 1])
                selected = settings.getroot().findtext("RunConfiguration/TestCaseFilter")
                results = Path(arguments[arguments.index("--results-directory") + 1])
                results.mkdir(parents=True, exist_ok=True)
                output_argument = next(
                    (value for value in arguments if value.startswith("-p:OutputPath=")),
                    None,
                )
                output_path = output_argument.split("=", 1)[1] if output_argument else None
                (results / "invocation.json").write_text(json.dumps({
                    "filter": selected,
                    "tmpdir": os.environ["TMPDIR"],
                    "shutdownTimeout": os.environ.get("VSTEST_TESTHOST_SHUTDOWN_TIMEOUT"),
                    "receipts": os.environ["NETWASM_CORPUS_RECEIPTS"],
                    "buildConfiguration": os.environ[
                        "NETWASM_TEST_BUILD_CONFIGURATION"
                    ],
                    "repositoryRoot": os.environ["NETWASM_TEST_REPOSITORY_ROOT"],
                    "dependencyRoot": os.environ["NETWASM_DEPENDENCY_ROOT"],
                    "coverage": "-p:CollectCoverage=true" in arguments,
                    "runSettings": arguments[arguments.index("--") + 1:],
                    "oneProcess": "-p:NetWasmTestsInOneProcess=true" in arguments,
                    "outputPath": output_path,
                }), encoding="utf-8")
                # coverlet.msbuild writes no report for a run with a failed test.
                failed_class = os.environ.get("FAIL_CLASS")
                failing = bool(failed_class) and failed_class in selected
                if "-p:CollectCoverage=true" in arguments and not failing:
                    if output_path is None or not Path(output_path).is_dir():
                        print("isolated output is missing")
                        raise SystemExit(8)
                    report = {
                        "Compiler.dll": {
                            "Compiler.cs": {
                                "Compiler": {
                                    "Run": {
                                        "Lines": {"10": 1},
                                        "Branches": [{
                                            "Line": 10,
                                            "Offset": 1,
                                            "EndOffset": 2,
                                            "Path": 0,
                                            "Ordinal": 0,
                                            "Hits": 1,
                                        }],
                                    }
                                }
                            }
                        }
                    }
                    coverlet_output = next(
                        value.split("=", 1)[1] for value in arguments if value.startswith("-p:CoverletOutput=")
                    )
                    Path(coverlet_output).parent.mkdir(parents=True, exist_ok=True)
                    Path(coverlet_output).write_text(
                        json.dumps(report),
                        encoding="utf-8",
                    )
                time.sleep(0.05)
                # The TRX the logger writes: a result for each test the filter selects, which the runner checks
                # against the shard's plan.
                logger = arguments[arguments.index("--logger") + 1]
                trx = results / logger.split("LogFileName=", 1)[1]
                namespace = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"
                run = ElementTree.Element(f"{{{namespace}}}TestRun")
                found = ElementTree.SubElement(run, f"{{{namespace}}}Results")
                for name in (
                    "NetWasm.Compiler.Tests.AlphaTests.First",
                    "NetWasm.Compiler.Tests.AlphaTests.Second(value: 1)",
                    "NetWasm.Compiler.Tests.BetaTests.Run",
                    "NetWasm.Compiler.Tests.GammaTests.Run",
                    "NetWasm.Compiler.Tests.DeltaTests.Run",
                ):
                    if name == os.environ.get("SKIP_RESULT"):
                        continue
                    if name.split("(", 1)[0] in selected or "." + name.split(".")[-2] + "." in selected:
                        ElementTree.SubElement(found, f"{{{namespace}}}UnitTestResult", testName=name)
                ElementTree.ElementTree(run).write(trx, encoding="utf-8", xml_declaration=True)
                if failing:
                    print("simulated compiler-test failure")
                    raise SystemExit(7)
                print("Passed!")
                """
            ),
            encoding="utf-8",
        )
        script.chmod(0o755)
        return script


if __name__ == "__main__":
    unittest.main()
