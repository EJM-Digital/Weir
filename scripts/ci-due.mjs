#!/usr/bin/env node
// Which ci.yml jobs are due for a change (the `changes` job), and which a push to main may leave out because its pull request
// already passed them on the very same files. docs/ci-cost.md says why in words; this is the one place the rules are written.
//
//   * A pull request runs the quick set: what its paths need, without the slow Windows server tests, Windows legs, packaging
//     and Deluno scenarios its paths cannot affect.
//   * A pull request that adds or changes release notes (docs/release-notes/v*) is a release: it runs everything.
//   * A push to main runs what its paths need, less what its pull request proved.
//   * A manual run runs everything. The nightly run runs the Windows legs.
//
// Usage (in ci.yml): EVENT=... IDLE=... FILTERS='${{ toJSON(steps.filter.outputs) }}' node scripts/ci-due.mjs >> "$GITHUB_OUTPUT"
//   env GH_TOKEN (actions: read, pull-requests: read), GITHUB_REPOSITORY, GITHUB_SHA
import { resolve } from "node:path";
import { pathToFileURL } from "node:url";

import { evaluateRun, gh, runJobs } from "./verify-ci-for-release.mjs";

// The jobs a pull request can prove for main, as GitHub names them: the ci.yml job, or that job's legs ("contract / ...").
const PROVABLE = {
  scripts_windows: ["scripts-windows"],
  server_linux: ["server-linux"],
  server_windows: ["server-windows"],
  web: ["web-dist", "web"],
  contract: ["contract"],
  contract_windows: ["contract-windows"],
  tray: ["tray"],
  packaging: ["packaging"],
  packaging_windows: ["packaging-windows"],
  deluno: ["deluno"],
};

/** The flags that are due by event and paths alone. `filters` holds each path filter's "true" or "false". */
export function dueByPaths({ event, filters = {} }) {
  const on = (name) => filters[name] === "true";
  const manual = event === "workflow_dispatch";
  const nightly = event === "schedule";
  const pullRequest = event === "pull_request";
  const mainPush = event === "push";
  const all = manual || on("workflows") || on("release");

  const windowsPaths = all || on("windows") || on("media_tools");
  // A Windows leg is due when its Linux twin is. A pull request also needs a Windows path in it, and the nightly run always runs them.
  const windowsLeg = (due) => nightly || (due && (!pullRequest || windowsPaths));

  const server = all || on("server") || on("media_tools") || on("coverage_floors");
  const web = all || on("server") || on("harness") || on("web") || on("coverage_floors");
  const contract = all || on("server") || on("coverage_floors");
  // packaging's own filter is narrow on a pull request; a server or web change outside it is packaged once it lands on main.
  const packaging = all || on("packaging") || (mainPush && (on("server") || on("web")));
  return {
    scripts_windows: all || nightly || on("scripts_windows"),
    server_linux: server,
    // On a pull request the slowest job, so only for a Windows path, or when the coverage floors change and are measured afresh.
    server_windows: server && (!pullRequest || windowsPaths || on("coverage_floors")),
    // The audits and the browser tests run on pull requests; a push to main was a squash merge its pull request ran them on.
    server_audit: !mainPush && (all || on("server")),
    web,
    web_audit: !mainPush && (all || on("web")),
    e2e: !mainPush && web,
    contract,
    contract_windows: windowsLeg(contract),
    tray: all || on("tray") || on("coverage_floors"),
    packaging,
    packaging_windows: windowsLeg(packaging),
    // The scenarios with a real Deluno take longest: for a release, by hand, and when the code that talks to Deluno changes.
    deluno: manual || on("release") || on("deluno"),
    // Built under QEMU, which is slow, so only when the image changes.
    arm64: manual || on("docker"),
  };
}

/** The flags whose jobs passed in a pull request's run: every job of the flag is there, at least one leg passed, and none did otherwise. */
export function provenBy(jobs) {
  const passed = (id) => {
    const own = jobs.filter((job) => job.name === id || job.name.startsWith(`${id} / `) || job.name.startsWith(`${id} (`));
    return own.some((job) => job.conclusion === "success") && own.every((job) => ["success", "skipped"].includes(job.conclusion));
  };
  return new Set(Object.keys(PROVABLE).filter((flag) => PROVABLE[flag].every(passed)));
}

/** Every output of the `changes` job's flags step, as booleans. */
export function decide({ event, idle = false, filters = {}, proven = new Set() }) {
  const due = dueByPaths({ event, filters });
  if (idle) for (const flag of Object.keys(due)) due[flag] = false;
  const reused = new Set([...proven].filter((flag) => due[flag]));
  // The server's coverage is the Linux and Windows tests' together, read from one run: when Windows still has to run here, so does Linux.
  if (due.server_windows && !reused.has("server_windows")) reused.delete("server_linux");

  const run = {};
  for (const [flag, value] of Object.entries(due)) run[flag] = value && !reused.has(flag);
  // Each coverage figure is judged only in a run that measured all of it.
  run.coverage_server = run.server_linux && run.server_windows;
  run.coverage_out_of_process = run.contract && run.e2e;
  run.coverage = run.coverage_server || run.coverage_out_of_process || run.tray || (run.web && run.e2e);

  const shown = (flag) => run[flag] || reused.has(flag);
  return {
    run,
    reused,
    // What the release reads: due here and passing (ci-passed sees to that), or passed already on the same files.
    windowsProof: shown("contract_windows") && shown("packaging_windows"),
    delunoProof: shown("deluno"),
  };
}

/**
 * The pull request run that tested exactly the files of `sha`, a squash merge on main: the pull request's last commit has the same
 * tree, and already held everything main had before the merge, so the merge GitHub tested then was this tree too. Returns
 * { run, jobs }, or { why } when there is none.
 */
export function pullRequestProof({ repository, sha, ask = gh }) {
  const api = (path) => ask(["api", `repos/${repository}/${path}`]);
  const commit = api(`commits/${sha}`);
  const pull = api(`commits/${sha}/pulls`).find((candidate) => candidate.merged_at && candidate.merge_commit_sha === sha);
  if (!pull) return { why: "no merged pull request made this commit" };
  const head = pull.head.sha;
  if (commit.parents.length !== 1) return { why: "the commit is not a squash merge" };
  if (api(`commits/${head}`).commit.tree.sha !== commit.commit.tree.sha) return { why: `the merged files differ from pull request ${pull.number}'s last commit` };
  if (api(`compare/${commit.parents[0].sha}...${head}`).behind_by !== 0) return { why: `main had moved on since pull request ${pull.number} was last brought up to date` };
  const runs = api(`actions/workflows/ci.yml/runs?head_sha=${head}&event=pull_request&status=completed&per_page=20`).workflow_runs;
  for (const found of runs) {
    const run = { databaseId: found.id, event: found.event, status: found.status, conclusion: found.conclusion, url: found.html_url };
    if (found.head_sha !== head || run.conclusion !== "success") continue;
    const jobs = runJobs(repository, run.databaseId, ask);
    if (evaluateRun(run, jobs, undefined, ["pull_request"]).length === 0) return { run, jobs };
  }
  return { why: `pull request ${pull.number} has no passing CI run on its last commit` };
}

/** The step: prints the outputs to `write` and says what it decided to `log`; returns the decision. */
export function main(env, { ask = gh, write = (line) => process.stdout.write(`${line}\n`), log = (line) => process.stderr.write(`${line}\n`) } = {}) {
  const event = env.EVENT;
  if (!["push", "pull_request", "schedule", "workflow_dispatch"].includes(event)) throw new Error(`Unknown EVENT: ${event}`);
  const idle = env.IDLE === "true";
  const filters = JSON.parse(env.FILTERS || "{}") ?? {};
  let proven = new Set();
  let provenRun = "";
  if (event === "push") {
    // Anything that stops the look-up means a full run, never a skipped one.
    try {
      const proof = pullRequestProof({ repository: env.GITHUB_REPOSITORY, sha: env.GITHUB_SHA, ask });
      if (proof.run) {
        proven = provenBy(proof.jobs);
        provenRun = proof.run.url;
      } else {
        log(`Nothing is reused from a pull request: ${proof.why}.`);
      }
    } catch (error) {
      log(`Nothing is reused from a pull request: GitHub could not be asked (${String(error.message).split("\n")[0]}).`);
    }
  }
  const decision = decide({ event, idle, filters, proven });
  for (const [flag, value] of Object.entries(decision.run)) write(`run_${flag}=${value}`);
  write(`windows_proof=${decision.windowsProof}`);
  write(`deluno_proof=${decision.delunoProof}`);
  write(`reused=${[...decision.reused].join(" ")}`);
  write(`reused_run=${decision.reused.size > 0 ? provenRun : ""}`);
  log(`Due: ${Object.keys(decision.run).filter((flag) => decision.run[flag]).join(", ") || "nothing"}.`);
  if (decision.reused.size > 0) log(`Already passed on the same files in ${provenRun}: ${[...decision.reused].join(", ")}.`);
  return decision;
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) main(process.env);
