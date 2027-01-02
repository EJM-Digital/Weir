// node --test scripts/check-node-test-skips.test.mjs
import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";

import { checkSkips, readTests, windowsTestFiles } from "./check-node-test-skips.mjs";

const script = fileURLToPath(new URL("./check-node-test-skips.mjs", import.meta.url));
const root = path.resolve(path.dirname(script), "..");
const ran = (file, name = "it works") => `<testcase name="${name}" time="0.1" classname="test" file="/repo/${file}"/>`;
const skipped = (file, name = "it works") => `<testcase name="${name}" time="0" classname="test" file="C:\\repo\\${file}">\n<skipped type="skipped" message="true"/>\n</testcase>`;
const report = (...cases) => `<testsuites>\n${cases.join("\n")}\n</testsuites>`;
const allRan = windowsTestFiles.map((file) => ran(file));

const run = (...args) => spawnSync(process.execPath, [script, ...args], { encoding: "utf8" });

test("a test that only runs on Windows may skip on Linux and never on Windows", () => {
  const tests = readTests(report(...allRan, skipped(windowsTestFiles[0], "needs PowerShell")));
  assert.deepEqual(checkSkips(tests, "linux"), []);
  assert.deepEqual(checkSkips(tests, "windows"), ['scenarios-in-ci-tray.test.mjs: "needs PowerShell" was skipped, and no other CI job runs it.']);
});

test("a skip in any other file fails on Linux, whatever its guard looks like", () => {
  const tests = readTests(report(...allRan, skipped("scripts/new.test.mjs"), ran("scripts/other.test.mjs")));
  assert.deepEqual(checkSkips(tests, "linux"), ['new.test.mjs: "it works" was skipped, and no other CI job runs it.']);
});

test("a test name may hold the characters that end a tag", () => {
  const tests = readTests(report(ran("scripts/a.test.mjs", "1 > 0 and <br/> stays"), skipped("scripts/b.test.mjs", "a -> b")));
  assert.deepEqual(tests, [
    { name: "1 > 0 and <br/> stays", file: "a.test.mjs", skipped: false },
    { name: "a -> b", file: "b.test.mjs", skipped: true },
  ]);
});

test("a Windows file that reported nothing fails, so the list cannot name a file that is gone", () => {
  assert.deepEqual(checkSkips(readTests(report(...allRan.slice(1))), "windows"), ["scenarios-in-ci-tray.test.mjs reported no test at all."]);
});

test("the command lists the Windows files, and each one exists", () => {
  const listed = run("--list");
  assert.equal(listed.status, 0);
  assert.deepEqual(listed.stdout.trim().split("\n"), windowsTestFiles);
  for (const file of windowsTestFiles) assert.ok(existsSync(path.join(root, file)), file);
});

test("the command reads a report node wrote, and passes, fails or refuses", () => {
  const folder = mkdtempSync(path.join(tmpdir(), "weir-node-skips-"));
  try {
    const file = path.join(folder, "junit.xml");
    writeFileSync(file, report(...allRan));
    const passed = run(file, "windows");
    assert.equal(passed.status, 0, passed.stderr);
    assert.match(passed.stdout, /4 script tests, 0 skipped on windows/);

    writeFileSync(file, report(...allRan, skipped("scripts/new.test.mjs")));
    const failed = run(file, "linux");
    assert.equal(failed.status, 1);
    assert.match(failed.stderr, /new\.test\.mjs/);

    assert.equal(run(file, "mac").status, 2);
    assert.equal(run().status, 2);
  } finally {
    rmSync(folder, { recursive: true, force: true });
  }
});

test("both CI jobs that run script tests check their report", () => {
  const ci = readFileSync(path.join(root, ".github", "workflows", "ci.yml"), "utf8");
  assert.match(ci, /check-node-test-skips\.mjs artifacts\/node-tests\.xml linux/);
  assert.match(ci, /check-node-test-skips\.mjs artifacts\/node-tests\.xml windows/);
  assert.match(ci, /needs: \[changes, repo-checks, scripts-windows,/);
});
