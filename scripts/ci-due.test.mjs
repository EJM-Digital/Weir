// node --test scripts/ci-due.test.mjs
// Which jobs a change runs, and which a push to main may leave out because its pull request passed them on the same files.
import assert from "node:assert/strict";
import { execFileSync, spawnSync } from "node:child_process";
import { readFileSync } from "node:fs";
import path from "node:path";
import { test } from "node:test";

import { decide, dueByPaths, main, provenBy, pullRequestProof } from "./ci-due.mjs";
import { GATES } from "./ci-passed.mjs";
import { rootOf } from "./repository-root.mjs";
import { partOfShard, SHARDS } from "./scenarios-ci/shards.mjs";
import { patternToRegExp } from "./select-mutation-targets.mjs";

const root = rootOf(import.meta.url);
const ci = readFileSync(path.join(root, ".github", "workflows", "ci.yml"), "utf8").replace(/\r\n/g, "\n");
const on = (...names) => Object.fromEntries(names.map((name) => [name, "true"]));
const due = (event, ...filters) => Object.entries(decide({ event, filters: on(...filters) }).run).filter(([, value]) => value).map(([flag]) => flag).sort();

const QUICK_SERVER = ["contract", "coverage", "coverage_out_of_process", "e2e", "server_audit", "server_linux", "web"];
const PASSED = ["server_linux", "web", "contract"];

test("a server change on a pull request runs the quick set, without the Windows, packaging and Deluno jobs", () => {
  assert.deepEqual(due("pull_request", "server"), QUICK_SERVER);
});

test("a web change runs the web jobs, and a documentation change none", () => {
  assert.deepEqual(due("pull_request", "web"), ["coverage", "e2e", "web", "web_audit"]);
  assert.deepEqual(due("pull_request"), []);
});

test("a Windows path adds the Windows tests, and with them the server's coverage", () => {
  const flags = due("pull_request", "server", "windows");
  for (const flag of ["server_windows", "contract_windows", "coverage_server"]) assert.ok(flags.includes(flag), flag);
  assert.ok(!flags.includes("deluno"));
});

test("changed coverage floors are measured afresh, the server's on both systems", () => {
  const flags = due("pull_request", "coverage_floors");
  for (const flag of ["coverage_server", "coverage_out_of_process", "tray", "web", "e2e"]) assert.ok(flags.includes(flag), flag);
});

test("the Deluno scenarios run for the code that talks to Deluno, for a release and by hand, not for any other change", () => {
  assert.ok(due("pull_request", "server", "deluno").includes("deluno"));
  assert.ok(due("pull_request", "release").includes("deluno"));
  assert.ok(due("workflow_dispatch").includes("deluno"));
  for (const filters of [["server"], ["web"], ["packaging"], ["workflows"]]) assert.ok(!due("pull_request", ...filters).includes("deluno"), filters.join());
  assert.ok(!due("schedule").includes("deluno"));
});

test("a pull request with release notes runs everything but the emulated image, and a manual run that too", () => {
  const all = Object.keys(dueByPaths({ event: "workflow_dispatch" })).concat("coverage", "coverage_server", "coverage_out_of_process").sort();
  assert.deepEqual(due("workflow_dispatch"), all);
  assert.deepEqual(due("pull_request", "release"), all.filter((flag) => flag !== "arm64"));
});

test("the nightly run is the Windows legs, and nothing when main is idle", () => {
  assert.deepEqual(due("schedule"), ["contract_windows", "packaging_windows", "scripts_windows"]);
  const idle = decide({ event: "schedule", idle: true });
  assert.ok(Object.values(idle.run).every((value) => value === false));
  assert.equal(idle.windowsProof, false);
});

test("a push to main that its pull request proved in full runs none of it again, and still stands as the release's proof", () => {
  const filters = on("server", "web", "release");
  const proven = new Set(Object.keys(dueByPaths({ event: "push", filters })));
  const decision = decide({ event: "push", filters, proven });
  assert.ok(Object.values(decision.run).every((value) => value === false));
  assert.equal(decision.windowsProof, true);
  assert.equal(decision.delunoProof, true);
});

test("after a quick pull request, main runs what the pull request left out, and Linux again beside Windows for the coverage of both", () => {
  const decision = decide({ event: "push", filters: on("server"), proven: new Set(PASSED) });
  const ran = Object.keys(decision.run).filter((flag) => decision.run[flag]).sort();
  assert.deepEqual(ran, ["contract_windows", "coverage", "coverage_server", "packaging", "packaging_windows", "server_linux", "server_windows"]);
  assert.deepEqual([...decision.reused].sort(), ["contract", "web"]);
  assert.equal(decision.windowsProof, true);
  assert.equal(decision.delunoProof, false);
});

test("a flag that was never due is not proof of anything", () => {
  assert.equal(decide({ event: "push", filters: on("web"), proven: new Set(["contract_windows", "deluno"]) }).windowsProof, false);
  assert.equal(decide({ event: "push", filters: {}, proven: new Set(["deluno"]) }).delunoProof, false);
});

const job = (name, conclusion = "success") => ({ name, conclusion });

test("a job counts as passed only when all its legs did, and a job whose name merely starts the same is another job", () => {
  assert.deepEqual([...provenBy([job("contract / contract (a, linux)"), job("contract / contract (b, linux)"), job("web"), job("web-dist")])], ["web", "contract"]);
  assert.ok(!provenBy([job("contract / contract (a, linux)"), job("contract / contract (b, linux)", "failure")]).has("contract"));
  assert.ok(!provenBy([job("contract-windows / contract (a, windows)")]).has("contract"));
  assert.ok(!provenBy([job("packaging", "skipped")]).has("packaging"));
  assert.ok(provenBy([job("packaging / docker-smoke"), job("packaging / docker-arm64-smoke", "skipped")]).has("packaging"));
  assert.ok(!provenBy([job("web")]).has("web"));
});

const MERGED = "a".repeat(40);
const HEAD = "b".repeat(40);
const BASE = "c".repeat(40);

/** GitHub's answers for a squash merge of pull request 7, whose CI passed; each part can be changed. */
function github({ headTree = "t", behind = 0, parents = [{ sha: BASE }], pulls, conclusion = "success", verdict = "success", jobs } = {}) {
  return (args) => {
    if (args[0] === "run") {
      const ciPassed = { name: "ci-passed", conclusion: verdict, steps: [{ name: "Every job that was due passed", conclusion: verdict }] };
      return { jobs: [ciPassed, ...(jobs ?? [job("server-linux"), job("web"), job("web-dist"), job("contract / contract (a, linux)")])] };
    }
    const asked = args[1].replace("repos/o/r/", "");
    if (asked === `commits/${MERGED}`) return { commit: { tree: { sha: "t" } }, parents };
    if (asked === `commits/${MERGED}/pulls`) return pulls ?? [{ number: 7, merged_at: "2027-01-02", merge_commit_sha: MERGED, head: { sha: HEAD } }];
    if (asked === `commits/${HEAD}`) return { commit: { tree: { sha: headTree } } };
    if (asked === `compare/${BASE}...${HEAD}`) return { behind_by: behind };
    if (asked.startsWith("actions/workflows/ci.yml/runs?")) return { workflow_runs: [{ id: 1, event: "pull_request", status: "completed", conclusion, head_sha: HEAD, html_url: "https://example.test/1" }] };
    throw new Error(`unexpected ${asked}`);
  };
}
const proof = (answers) => pullRequestProof({ repository: "o/r", sha: MERGED, ask: github(answers) });

test("the pull request's run is the proof when it tested exactly the merged files", () => {
  assert.equal(proof().run.url, "https://example.test/1");
});

test("nothing is reused when the files, the base or the run do not match", () => {
  assert.match(proof({ headTree: "other" }).why, /differ from pull request 7/);
  assert.match(proof({ behind: 2 }).why, /main had moved on/);
  assert.match(proof({ pulls: [] }).why, /no merged pull request/);
  assert.match(proof({ pulls: [{ number: 8, merged_at: null, merge_commit_sha: MERGED, head: { sha: HEAD } }] }).why, /no merged pull request/);
  assert.match(proof({ parents: [{ sha: BASE }, { sha: HEAD }] }).why, /not a squash merge/);
  assert.match(proof({ conclusion: "failure" }).why, /no passing CI run/);
  assert.match(proof({ verdict: "failure" }).why, /no passing CI run/);
});

function step(env, ask) {
  const lines = [];
  const said = [];
  main({ GITHUB_REPOSITORY: "o/r", GITHUB_SHA: MERGED, ...env }, { ask, write: (line) => lines.push(line), log: (line) => said.push(line) });
  return { outputs: Object.fromEntries(lines.map((line) => line.split(/=(.*)/s).slice(0, 2))), said: said.join("\n") };
}

test("the step publishes every flag, and names the run a skipped job passed in", () => {
  const { outputs, said } = step({ EVENT: "push", FILTERS: JSON.stringify(on("server")) }, github());
  assert.equal(outputs.run_contract, "false");
  assert.equal(outputs.run_server_windows, "true");
  assert.equal(outputs.reused, "web contract");
  assert.equal(outputs.reused_run, "https://example.test/1");
  assert.match(said, /Already passed on the same files in https:\/\/example.test\/1: web, contract/);
});

test("when GitHub cannot be asked, or there is no proof, everything due runs", () => {
  const broken = step({ EVENT: "push", FILTERS: JSON.stringify(on("server")) }, () => { throw new Error("offline\nmore"); });
  assert.equal(broken.outputs.run_contract, "true");
  assert.match(broken.said, /could not be asked \(offline\)/);
  const differs = step({ EVENT: "push", FILTERS: JSON.stringify(on("server")) }, github({ behind: 1 }));
  assert.equal(differs.outputs.run_contract, "true");
  assert.equal(differs.outputs.reused_run, "");
});

test("a pull request never asks for an earlier run, a run with no filters is a manual or nightly one, and an unknown event is refused", () => {
  const never = () => assert.fail("asked GitHub");
  assert.equal(step({ EVENT: "pull_request", FILTERS: JSON.stringify(on("server")) }, never).outputs.run_contract, "true");
  assert.equal(step({ EVENT: "workflow_dispatch" }, never).outputs.run_deluno, "true");
  assert.equal(step({ EVENT: "schedule", IDLE: "true", FILTERS: "{}" }, never).outputs.run_contract_windows, "false");
  assert.throws(() => step({ EVENT: "release" }, never), /Unknown EVENT/);
});

test("run as a command it writes the outputs to stdout, for GITHUB_OUTPUT, and what it decided to stderr", () => {
  const ran = spawnSync(process.execPath, [path.join(root, "scripts", "ci-due.mjs")], { encoding: "utf8", env: { ...process.env, EVENT: "pull_request", IDLE: "false", FILTERS: JSON.stringify(on("web")) } });
  assert.equal(ran.status, 0, ran.stderr);
  assert.match(ran.stdout, /^run_web=true$/m);
  assert.ok(ran.stdout.trim().split("\n").every((line) => /^[a-z_0-9]+=/.test(line)), ran.stdout);
  assert.match(ran.stderr, /^Due: web, /);
});

test("nothing due is said in words", () => {
  assert.match(step({ EVENT: "pull_request", FILTERS: "null" }, () => assert.fail("asked GitHub")).said, /^Due: nothing\.$/);
});

// --- ci.yml ------------------------------------------------------------------------------------------------------------------

const filterPatterns = (name) => {
  const block = new RegExp(`\n {12}${name}:\n((?: {14}.*\n)+)`).exec(ci)[1];
  return [...block.matchAll(/- '([^']+)'/g)].map((match) => match[1]);
};

test("ci.yml publishes every flag the script writes, and has every filter it reads", () => {
  const { outputs } = step({ EVENT: "workflow_dispatch" }, () => assert.fail("asked GitHub"));
  for (const name of Object.keys(outputs)) assert.ok(ci.includes(`      ${name}: \${{ steps.flags.outputs.${name} }}\n`), name);
  for (const flag of Object.values(GATES).filter(Boolean)) assert.ok(flag in outputs, flag);
  const script = readFileSync(path.join(root, "scripts", "ci-due.mjs"), "utf8");
  for (const [, name] of script.matchAll(/\bon\("([a-z_]+)"\)/g)) assert.ok(filterPatterns(name).length > 0, name);
});

test("every server file named for a media manager, a hand-off or a webhook is matched by the deluno filter", () => {
  const matchers = filterPatterns("deluno").map((pattern) => patternToRegExp(pattern));
  const files = execFileSync("git", ["ls-files", "apps/server/src"], { cwd: root, encoding: "utf8", maxBuffer: 64 * 1024 * 1024 }).split("\n").filter(Boolean);
  const named = files.filter((file) => /MediaManager|ManagerQueue|Hand(?:off|back)|Deluno|Webhook/.test(file));
  assert.ok(named.length > 20, `found ${named.length}`);
  assert.deepEqual(named.filter((file) => !matchers.some((matcher) => matcher.test(file))), []);
});

// --- the two parts of a shard ------------------------------------------------------------------------------------------------

test("a shard's two parts hold each of its scenarios once", () => {
  const ids = Object.keys(SHARDS["with-deluno"].scenarios);
  const waits = partOfShard("with-deluno-waits");
  const rest = partOfShard("with-deluno-rest");
  assert.deepEqual(ids.filter(waits.includes), ["deluno-deleted-before-cleaning"]);
  assert.deepEqual(ids.filter((id) => waits.includes(id) === rest.includes(id)), []);
  assert.equal(waits.shard, "with-deluno");
  assert.equal(partOfShard("with-deluno").shard, "with-deluno");
  assert.ok(ids.every(partOfShard("with-deluno").includes));
  assert.equal(partOfShard("no-such-rest").shard, "no-such-rest");
});
