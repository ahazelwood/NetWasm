#!/usr/bin/env node
// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

import { existsSync } from "node:fs";
import { mkdir, writeFile } from "node:fs/promises";
import { basename, dirname, isAbsolute, normalize } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

import { rolldown } from "rolldown";

// The SDK's entries import every file by its file: URL, and rolldown keeps a
// URL it cannot resolve as an external import, which would ship the build
// machine's path in the bundle. A missing file fails the bundle instead, as a
// missing relative or absolute import does.
const fileUrls = {
  name: "netwasm-file-urls",
  resolveId(source, importer) {
    if (!source.startsWith("file:")) return null;
    const path = fileURLToPath(source);
    if (!existsSync(path)) {
      throw new Error(`NW-BUNDLE-003: ${importer ?? "the entry"} imports ${path}, which does not exist`);
    }
    return path;
  },
};

const arguments_ = process.argv.slice(2);
const command = readInvocation(arguments_);
if (command === null) {
  process.stderr.write("NW-BUNDLE-001: invalid bundler invocation\n");
  process.exitCode = 2;
} else {
  try {
    await command();
  } catch (error) {
    process.stderr.write(`NW-BUNDLE-002: bundling failed: ${describe(error)}\n`);
    process.exitCode = 1;
  }
}

// The first line of each error, without terminal colours: rolldown reports
// every unresolved import of a build as one error.
function describe(error) {
  const errors = Array.isArray(error?.errors) && error.errors.length !== 0 ? error.errors : [error];
  return errors.map(value => String(value?.message ?? value).replace(/\u001b\[[0-9;]*m/gu, "").split("\n")[0].trim())
    .join("; ");
}

function readInvocation(values) {
  if (values[0] !== "bundle" || values.length !== 8 && values.length !== 12
      || values[2] !== "--output"
      || values[4] !== "--platform"
      || !["browser", "node"].includes(values[5])
      || values[6] !== "--minify"
      || !["true", "false"].includes(values[7])
      || !isAbsolute(values[1])
      || !isAbsolute(values[3])) {
    return null;
  }
  const entry = { input: values[1], output: values[3] };
  const minify = values[7] === "true";
  if (values.length === 8) return async () => write(entry.output, await bundle(entry.input, values[5], minify));
  // The worker's file imports the page's by its name, so the two are in one folder under different names.
  if (values[8] !== "--worker" || values[10] !== "--worker-output" || values[5] !== "browser"
      || !isAbsolute(values[9]) || !isAbsolute(values[11])
      || dirname(values[3]) !== dirname(values[11])
      || basename(values[3]).toLowerCase() === basename(values[11]).toLowerCase()) {
    return null;
  }
  return () => bundleWithWorker(entry, { input: values[9], output: values[11] }, minify);
}

async function bundle(input, platform, minify) {
  const chunks = await generate(input, platform, { codeSplitting: false, minify });
  if (chunks.length !== 1 || chunks[0].type !== "chunk" || chunks[0].isEntry !== true) {
    throw new Error("bundler did not produce one entry chunk");
  }
  return chunks[0];
}

// A page and a worker of one program are mostly the same code. The page's bundle is what it would be alone, and exports what the
// worker's shares with it. When that would take a third file, as for an app's module that loads another one later, each is a bundle
// of its own.
async function bundleWithWorker(page, worker, minify) {
  const importPage = {
    name: "netwasm-worker-of-page",
    transform: (code, id) => normalize(id) === normalize(worker.input) ? `import ${JSON.stringify(pathToFileURL(page.input).href)};\n${code}` : null,
  };
  const chunks = await generate({ page: page.input, worker: worker.input }, "browser", {
    entryFileNames: chunk => basename(chunk.name === "page" ? page.output : worker.output),
    minify,
    // The names last from one build to the next, so a browser that has another build's page file reports a missing export, or
    // finds the function it asked for, and never takes one for another.
    minifyInternalExports: false,
  }, { plugins: [importPage], preserveEntrySignatures: "allow-extension" });
  const find = name => chunks.find(chunk => chunk.type === "chunk" && chunk.isEntry && chunk.name === name);
  const shared = chunks.length === 2 && find("page")?.imports.length === 0 && find("worker") !== undefined;
  const pageChunk = shared ? find("page") : await bundle(page.input, "browser", minify);
  const workerChunk = shared ? find("worker") : await bundle(worker.input, "browser", minify);
  await mkdir(dirname(worker.output), { recursive: true });
  await writeFile(worker.output, workerChunk.code, "utf8");
  // One list for both, since the build bundles both or neither.
  await write(page.output, { code: pageChunk.code, moduleIds: [...new Set([...pageChunk.moduleIds, ...workerChunk.moduleIds])] });
}

async function generate(input, platform, output, { plugins = [], ...options } = {}) {
  const build = await rolldown({
    // Region comments name each source by its path on the build machine.
    experimental: { attachDebugInfo: "none" },
    external: id => platform === "node" && id.startsWith("node:"),
    input,
    platform,
    plugins: [fileUrls, ...plugins],
    treeshake: true,
    ...options,
  });
  try {
    return (await build.generate({ format: "esm", sourcemap: false, ...output })).output;
  } finally {
    await build.close();
  }
}

async function write(output, { code, moduleIds }) {
  await mkdir(dirname(output), { recursive: true });
  await writeFile(output, code, "utf8");
  // The files the bundle read, so a build can tell when bundling again would write the same.
  // Rolldown's own modules start with a NUL; any other kind of module leaves no list.
  if (moduleIds.every(id => isAbsolute(id) || id.startsWith("\0"))) {
    await writeFile(`${output}.inputs.json`, JSON.stringify(moduleIds.filter(id => isAbsolute(id))), "utf8");
  }
}
