// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { mkdtemp, readdir, readFile, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import path from "node:path";
import test from "node:test";
import { fileURLToPath, pathToFileURL } from "node:url";

const command = fileURLToPath(new URL("./netwasm-bundle.mjs", import.meta.url));

function run(...arguments_) {
  return spawnSync(process.execPath, [command, ...arguments_], { encoding: "utf8" });
}

async function withDirectory(action) {
  const directory = await mkdtemp(path.join(tmpdir(), "netwasm-bundle-"));
  try {
    return await action(directory);
  } finally {
    await rm(directory, { recursive: true, force: true });
  }
}

// Issue #141: the SDK's entries import files by file: URL, which rolldown keeps
// as an external import when the file is missing, shipping the build
// machine's path. A missing file fails the bundle and names its path, and no
// bundle, minified or not, carries a path of the build machine.
test("fails on a missing file and keeps build-machine paths out of a bundle", async () => {
  await withDirectory(async directory => {
    const present = path.join(directory, "present.mjs");
    const missing = path.join(directory, "missing", "host.mjs");
    await writeFile(present, "export const present = 42;\n");
    const entry = path.join(directory, "entry.mjs");
    const output = path.join(directory, "out", "entry.mjs");
    await writeFile(entry,
      `import { present } from ${JSON.stringify(pathToFileURL(present).href)};\n`
      + "export const value = present;\n");
    for (const minify of ["false", "true"]) {
      const result = run("bundle", entry, "--output", output, "--platform", "browser", "--minify", minify);
      assert.equal(result.status, 0, result.stderr);
      const text = await readFile(output, "utf8");
      assert.ok(text.includes("42"));
      assert.ok(!text.includes("file:"));
      assert.ok(!text.includes(path.basename(directory)), text);
    }

    await writeFile(entry,
      `import { present } from ${JSON.stringify(pathToFileURL(present).href)};\n`
      + `import { host } from ${JSON.stringify(pathToFileURL(missing).href)};\n`
      + "export const value = present + host;\n");
    const rejected = run("bundle", entry, "--output", path.join(directory, "rejected.mjs"),
      "--platform", "browser", "--minify", "false");
    assert.equal(rejected.status, 1);
    assert.match(rejected.stderr, /NW-BUNDLE-002: bundling failed: NW-BUNDLE-003: /u);
    assert.ok(rejected.stderr.includes(missing), rejected.stderr);

    // A missing relative import names what could not be resolved too.
    await writeFile(entry, "import { helper } from \"./helper.mjs\";\nexport const value = helper;\n");
    const relative = run("bundle", entry, "--output", path.join(directory, "relative.mjs"),
      "--platform", "browser", "--minify", "false");
    assert.equal(relative.status, 1);
    assert.match(relative.stderr, /NW-BUNDLE-002: bundling failed: .*\.\/helper\.mjs/u);
  });
});

// Writes the entries of a page and a worker that share a module, bundles them together, and gives the folder of the bundles.
async function bundleTogether(directory, { page = "", worker = "", minify = "true" } = {}) {
  await writeFile(path.join(directory, "shared.mjs"),
    "export class Failure extends Error {}\nexport const fail = () => { throw new Failure(\"shared-code\"); };\n");
  await writeFile(path.join(directory, "page-entry.mjs"),
    `import { fail } from "./shared.mjs";\n${page}export const openPage = () => fail();\n`);
  await writeFile(path.join(directory, "worker-entry.mjs"),
    "import { Failure, fail } from \"./shared.mjs\";\n" + worker
    + "try { fail(); } catch (error) { globalThis.workerSaw = [error instanceof Failure, import.meta.url]; }\n");
  // A folder for each, since Node.js loads a module once.
  const folder = path.join(directory, `out-${minify}`);
  const result = run("bundle", path.join(directory, "page-entry.mjs"), "--output", path.join(folder, "netwasm.page.mjs"),
    "--platform", "browser", "--minify", minify,
    "--worker", path.join(directory, "worker-entry.mjs"), "--worker-output", path.join(folder, "App.worker.mjs"));
  assert.equal(result.status, 0, result.stderr);
  return folder;
}

async function loadBoth(folder) {
  const page = await import(pathToFileURL(path.join(folder, "netwasm.page.mjs")).href);
  assert.throws(() => page.openPage(), { message: "shared-code" });
  const address = pathToFileURL(path.join(folder, "App.worker.mjs")).href;
  await import(address);
  assert.deepEqual(globalThis.workerSaw, [true, address]);
  delete globalThis.workerSaw;
}

test("a worker bundled with its page imports the code they share from the page's file", async () => {
  await withDirectory(async directory => {
    for (const minify of ["false", "true"]) {
      const folder = await bundleTogether(directory, { minify });
      assert.deepEqual((await readdir(folder)).sort(), ["App.worker.mjs", "netwasm.page.mjs", "netwasm.page.mjs.inputs.json"]);
      const page = await readFile(path.join(folder, "netwasm.page.mjs"), "utf8");
      const worker = await readFile(path.join(folder, "App.worker.mjs"), "utf8");
      assert.ok(page.includes("shared-code") && !worker.includes("shared-code"), worker);
      assert.doesNotMatch(page, /\bimport\s*[{"'(]/u);
      assert.match(worker, /from\s*"\.\/netwasm\.page\.mjs"/u);
      // By their own names, so a page file of another build is not taken for this one's.
      assert.match(worker, /\bfail\b/u);
      for (const text of [page, worker]) assert.ok(!text.includes(path.basename(directory)), text);
      const inputs = JSON.parse(await readFile(path.join(folder, "netwasm.page.mjs.inputs.json"), "utf8"));
      assert.deepEqual(inputs.map(input => path.basename(input)).sort(), ["page-entry.mjs", "shared.mjs", "worker-entry.mjs"]);
      await loadBoth(folder);
    }
  });
});

test("a page and a worker that would need a third file are bundled apart", async () => {
  await withDirectory(async directory => {
    await writeFile(path.join(directory, "later.mjs"), "export const later = \"loaded-later\";\n");
    const folder = await bundleTogether(directory, { page: "export const later = () => import(\"./later.mjs\");\n" });
    assert.deepEqual((await readdir(folder)).sort(), ["App.worker.mjs", "netwasm.page.mjs", "netwasm.page.mjs.inputs.json"]);
    const worker = await readFile(path.join(folder, "App.worker.mjs"), "utf8");
    assert.ok(worker.includes("shared-code") && !worker.includes("netwasm.page.mjs"), worker);
    assert.ok((await readFile(path.join(folder, "netwasm.page.mjs"), "utf8")).includes("loaded-later"));
    const inputs = JSON.parse(await readFile(path.join(folder, "netwasm.page.mjs.inputs.json"), "utf8"));
    assert.deepEqual(inputs.map(input => path.basename(input)).sort(),
      ["later.mjs", "page-entry.mjs", "shared.mjs", "worker-entry.mjs"]);
    await loadBoth(folder);
  });
});

test("rejects invalid invocations before bundling", async () => {
  await withDirectory(async directory => {
    for (const arguments_ of [
      [],
      ["bundle", "relative.mjs", "--output", path.join(directory, "out.mjs"), "--platform", "browser", "--minify", "false"],
      ["bundle", path.join(directory, "entry.mjs"), "--output", path.join(directory, "out.mjs"), "--platform", "browser",
        "--minify", "maybe"],
      ["bundle", path.join(directory, "entry.mjs"), "--output", path.join(directory, "out.mjs"), "--platform", "browser"],
      ["bundle", path.join(directory, "entry.mjs"), "--output", path.join(directory, "out.mjs"),
        "--platform", "deno", "--minify", "false"],
      ...[
        ["--worker", path.join(directory, "worker.mjs")],
        ["--client", path.join(directory, "worker.mjs"), "--worker-output", path.join(directory, "worker-out.mjs")],
        ["--worker", path.join(directory, "worker.mjs"), "--output", path.join(directory, "worker-out.mjs")],
        ["--worker", "worker.mjs", "--worker-output", path.join(directory, "worker-out.mjs")],
        ["--worker", path.join(directory, "worker.mjs"), "--worker-output", "worker-out.mjs"],
        ["--worker", path.join(directory, "worker.mjs"), "--worker-output", path.join(directory, "other", "worker-out.mjs")],
        ["--worker", path.join(directory, "worker.mjs"), "--worker-output", path.join(directory, "OUT.mjs")],
      ].map(worker => ["bundle", path.join(directory, "entry.mjs"), "--output", path.join(directory, "out.mjs"),
        "--platform", "browser", "--minify", "false", ...worker]),
      ["bundle", path.join(directory, "entry.mjs"), "--output", path.join(directory, "out.mjs"), "--platform", "node",
        "--minify", "false", "--worker", path.join(directory, "worker.mjs"), "--worker-output", path.join(directory, "worker-out.mjs")],
    ]) {
      const result = run(...arguments_);
      assert.equal(result.status, 2);
      assert.match(result.stderr, /NW-BUNDLE-001/u);
    }
  });
});
