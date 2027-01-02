#!/usr/bin/env node
// Fails when a node script test was skipped and no CI job runs it instead (#1409). Most script tests run on Linux, where the ones
// that need Windows PowerShell skip themselves, and a skip reads as a pass. Those files are listed here and run again on Windows,
// where nothing in them may skip; on Linux only they may. What is read is node's own junit report, so no way of writing a skip
// guard is missed.
//
//   node scripts/check-node-test-skips.mjs <junit report> <linux|windows>
//   node scripts/check-node-test-skips.mjs --list      the files the Windows job runs, for its command line
import { readFileSync } from "node:fs";
import path from "node:path";
import { pathToFileURL } from "node:url";

/** The test files that need Windows, which the scripts-windows job in ci.yml runs. */
export const windowsTestFiles = [
  "scripts/scenarios-in-ci-tray.test.mjs",
  "scripts/scenarios-vm-build-window.test.mjs",
  "scripts/scenarios-vm-run.test.mjs",
  "scripts/scenarios.test.mjs",
];

/** Every test in a junit report node wrote: its name, its file's name and whether it was skipped. */
export function readTests(junit) {
  return [...junit.matchAll(/<testcase((?:\s+\w+="[^"]*")*)\s*(?:\/>|>([\s\S]*?)<\/testcase>)/g)].map(([, attributes, body = ""]) => ({
    name: /\bname="([^"]*)"/.exec(attributes)[1],
    file: /\bfile="([^"]*)"/.exec(attributes)[1].split(/[\\/]/).at(-1),
    skipped: body.includes("<skipped"),
  }));
}

/** What is wrong with a leg's report, as one line each; nothing when every skip is accounted for. */
export function checkSkips(tests, platform) {
  const onWindows = windowsTestFiles.map((file) => path.posix.basename(file));
  const failures = tests
    .filter((test) => test.skipped && (platform === "windows" || !onWindows.includes(test.file)))
    .map((test) => `${test.file}: "${test.name}" was skipped, and no other CI job runs it.`);
  for (const file of onWindows.filter((name) => !tests.some((test) => test.file === name))) {
    failures.push(`${file} reported no test at all.`);
  }
  return failures;
}

function main() {
  const [report, platform] = process.argv.slice(2);
  if (report === "--list") {
    console.log(windowsTestFiles.join("\n"));
    return 0;
  }
  if (!report || (platform !== "linux" && platform !== "windows")) {
    console.error("Usage: check-node-test-skips.mjs <junit report> <linux|windows>, or --list");
    return 2;
  }
  const tests = readTests(readFileSync(report, "utf8"));
  const failures = checkSkips(tests, platform);
  for (const failure of failures) console.error(failure);
  console.log(`${tests.length} script tests, ${tests.filter((test) => test.skipped).length} skipped on ${platform}.`);
  return failures.length ? 1 : 0;
}

if (process.argv[1] && import.meta.url === pathToFileURL(path.resolve(process.argv[1])).href) {
  process.exitCode = main();
}
