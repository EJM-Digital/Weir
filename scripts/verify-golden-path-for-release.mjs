#!/usr/bin/env node
// Release gate: refuse to publish any tag, a release candidate included, unless Weir's installer check has passed on
// the exact commit the tag points at. There is no pass-through for a release candidate and no waiver: a release is
// proven before its tag, never after it (the owner, 11 Oct 2026, #954; the pass-through added in #907 is gone). The one
// exception is OWNER_DECISIONS below: a single named version the owner chose to release without the run.
//
// The proof (docs/release.md, "Proof before tagging") is a run of the real product on a clean machine, installed from
// that commit's own build: scripts/scenarios/Invoke-InstallerCheck.ps1 (the owner, 2 Jan 2027: GitHub's own tests, which have
// gates of their own, and this check are enough), or the full suite, Invoke-WeirScenarios.ps1. A passing run records its
// result as a GitHub commit status on the commit, and a failing run records a failure:
//
//   gh api repos/<owner>/<repo>/statuses/<sha> -f state=success -f context=golden-path \
//     -f description="..." -f target_url="<link to the evidence>"
//
// The gate passes only when the newest status with the context `golden-path` on this commit is `success`. A later
// `failure`, `error` or `pending` for the same context withdraws an earlier `success`, so the record always says
// how the latest run went.
//
// A pass also carries over (the owner, 16 Oct 2026). A `success` on an earlier commit X counts for the tagged commit Y
// when X is an ancestor of Y, no file that ships differs between them (scripts/release/shipped-paths.mjs, the one
// rule: a change to tests, scripts, docs or CI does not count, a version change or any shipped file does), and the pass
// was run for the version being tagged (its description ends in <version>+<short sha>). The nearest earlier commit that
// has any `golden-path` status decides, so a later failure on identical shipped files is never skipped. The checkout
// needs the full history (fetch-depth: 0).
//
// Usage (in release.yml):  node scripts/verify-golden-path-for-release.mjs
//   env GH_TOKEN (statuses: read), GITHUB_REPOSITORY, GITHUB_REF_NAME (the tag), GITHUB_SHA (else `git rev-parse HEAD`)
// Options: --sha <sha>, --tag <tag>
import { execFileSync } from "node:child_process";
import { resolve } from "node:path";
import { pathToFileURL } from "node:url";

import { sameShippedFiles } from "./release/shipped-paths.mjs";

export const GOLDEN_PATH_CONTEXT = "golden-path";

export const NO_PASSING_RUN =
  "This commit has no passing golden-path run. Run Weir's installer check on this exact build (see docs/release.md), then re-run the release.";

// Versions the owner chose to release without a run at all, each by name with what was done instead. An entry
// covers that exact version only, never records a pass, and does not cover a run that failed. Only the owner adds one.
export const OWNER_DECISIONS = Object.freeze({
  "1.0.0": Object.freeze({
    decided: "2 Jan 2027",
    instead:
      "a build of this code installed over rc.28 on the owner's own server, a real film followed from download to library, and " +
      "a fresh install and an update in a Windows VM. CI's own jobs, the Windows ones included, are still required.",
  }),
});

// The version a release tag names. Every `v*` tag is gated, so this refuses only what is not a release tag at all,
// rather than letting it through unjudged.
export function releaseVersion(tag) {
  const version = String(tag ?? "").replace(/^refs\/tags\//, "").replace(/^v/, "").split("+")[0];
  if (!/^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$/.test(version)) throw new Error(`Not a release tag: ${tag}`);
  return version;
}

// The newest status for a context. `statuses` are commit statuses as the API returns them (id, context, state,
// created_at, ...). Ids rise with time, so they settle two statuses created in the same second.
export function latestStatus(statuses, context = GOLDEN_PATH_CONTEXT) {
  let latest = null;
  for (const status of statuses) {
    if (status.context !== context) continue;
    if (!latest || Date.parse(status.created_at) > Date.parse(latest.created_at)
      || (status.created_at === latest.created_at && status.id > latest.id)) {
      latest = status;
    }
  }
  return latest;
}

// Judges a commit's statuses. Returns the reasons the golden path does not count; empty means it passed.
export function evaluateStatuses(statuses, context = GOLDEN_PATH_CONTEXT) {
  const latest = latestStatus(statuses, context);
  if (!latest) return [`no status with the context "${context}" is recorded`];
  if (latest.state !== "success") {
    return [`the latest "${context}" status is ${latest.state}${latest.description ? ` (${latest.description})` : ""}`];
  }
  return [];
}

// How many commits before the tagged one are looked at for a pass to carry over. Each one with identical shipped files
// costs one status lookup, so the reach is bounded; a pass further back than this is run again.
export const MAX_CARRY_COMMITS = 100;

// The version a pass was run for: its description ends in <version>+<short sha> (Invoke-WeirScenarios.ps1).
export function passedVersion(status) {
  return /(\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?)\+[0-9a-f]{7,40}\s*$/.exec(status?.description ?? "")?.[1] ?? null;
}

// Finds the pass that counts for `sha`, the commit being tagged as `version`: its own, else the nearest earlier commit's
// whose shipped files are identical. Returns { ok: true, sha, status, carried, reason } or { ok: false, problems },
// with failed: true when a run was made and did not pass.
// listStatuses(commit) returns that commit's statuses; git(args) runs git and throws on a non-zero exit.
export function findGoldenPathPass({ sha, version, listStatuses, git, maxCommits = MAX_CARRY_COMMITS }) {
  const own = listStatuses(sha);
  const ownProblems = evaluateStatuses(own);
  if (ownProblems.length === 0) return { ok: true, sha, status: latestStatus(own), carried: false, reason: "it is the tagged commit itself" };
  // A run recorded on this very commit that did not pass is the answer: an older pass cannot override it.
  if (latestStatus(own)) return { ok: false, failed: true, problems: ownProblems };

  let earlier;
  try {
    earlier = git(["rev-list", `--max-count=${maxCommits + 1}`, sha]).split("\n").map((line) => line.trim()).filter(Boolean).slice(1);
  } catch (error) {
    const why = String(error.message).split("\n")[0];
    return { ok: false, problems: [...ownProblems, `the commits before ${sha} could not be read (${why}); fetch the full history`] };
  }
  for (const candidate of earlier) {
    const same = sameShippedFiles(candidate, sha, git);
    if (!same.ok) {
      return { ok: false, problems: [...ownProblems, `no earlier commit with the same shipped files has a golden-path run (stopped at ${candidate}: ${same.reason})`] };
    }
    const statuses = listStatuses(candidate);
    const latest = latestStatus(statuses);
    if (!latest) continue;
    const problems = evaluateStatuses(statuses);
    if (problems.length > 0) {
      return { ok: false, failed: true, problems: [...ownProblems, `the nearest earlier commit with the same shipped files, ${candidate}, did not pass: ${problems.join("; ")}`] };
    }
    const ranFor = passedVersion(latest);
    if (ranFor === null) {
      return { ok: false, problems: [...ownProblems, `the pass on ${candidate} does not say which version it was run for (${latest.description || "no description"}), so it cannot be reused`] };
    }
    if (ranFor !== version) {
      return { ok: false, problems: [...ownProblems, `the pass on ${candidate} was run for ${ranFor}, and this tag is ${version}: a different version is a different build`] };
    }
    return { ok: true, sha: candidate, status: latest, carried: true, reason: same.reason };
  }
  return { ok: false, problems: [...ownProblems, `none of the ${earlier.length} commits before it has a golden-path run`] };
}

const runGit = (args) => execFileSync("git", args, { encoding: "utf8", maxBuffer: 256 * 1024 * 1024, stdio: ["ignore", "pipe", "pipe"] });

/** The statuses of a commit, newest information included; `execute` is execFileSync, which a test replaces. */
export function listStatuses(repository, sha, execute = execFileSync) {
  // One compact object per line, so a paginated listing needs no JSON array stitching.
  const output = execute(
    "gh",
    [
      "api", "--paginate", `repos/${repository}/commits/${sha}/statuses?per_page=100`,
      "--jq", ".[] | {id, context, state, description, target_url, created_at, creator: .creator.login}",
    ],
    { encoding: "utf8", maxBuffer: 64 * 1024 * 1024 },
  );
  return output.split("\n").filter((line) => line.trim()).map((line) => JSON.parse(line));
}

// Judges one tag on one commit and says why. `statusesOf(repository, sha)` lists the commit's statuses, `git(args)` runs
// git in the checkout, and `log` and `error` are where the verdict goes. Returns true when the release may go ahead.
// Every tag is judged, whatever its pre-release part: a release candidate needs the same record a stable release does.
export function runGate({ tag, repository, sha, statusesOf = listStatuses, git = runGit, log = console.log, error = console.error }) {
  const version = releaseVersion(tag);
  if (!repository) throw new Error("GITHUB_REPOSITORY must be set.");
  if (!/^[0-9a-f]{40}$/.test(sha ?? "")) throw new Error(`Not a full commit SHA: ${sha}`);
  log(`Release gate: Weir's installer check must already have passed on ${sha} before ${version} ships. GitHub's own tests have gates of their own.`);

  const found = findGoldenPathPass({ sha, version, listStatuses: (commit) => statusesOf(repository, commit), git });
  if (found.ok) {
    const passed = found.status;
    if (found.carried) {
      log(`PASS (carried over): "${GOLDEN_PATH_CONTEXT}" is success on ${found.sha}, an earlier commit, recorded by ${passed.creator} at ${passed.created_at}.`);
      log(`  Between ${found.sha} and ${sha}: ${found.reason}, so no file that ships changed, and the pass was run for ${version}. That pass is reused for this tag.`);
    } else {
      log(`PASS: "${GOLDEN_PATH_CONTEXT}" is success on ${sha}, recorded by ${passed.creator} at ${passed.created_at}.`);
    }
    if (passed.description) log(`  ${passed.description}`);
    if (passed.target_url) log(`  Evidence: ${passed.target_url}`);
    return true;
  }

  // Only a missing run is covered: a run that was made and did not pass is still the answer.
  const decision = Object.hasOwn(OWNER_DECISIONS, version) ? OWNER_DECISIONS[version] : null;
  if (decision && !found.failed) {
    log(`NOT RUN, allowed for ${version} only: the owner decided on ${decision.decided} to release it without a recorded run.`);
    log(`  Tested instead: ${decision.instead}`);
    return true;
  }

  error(`::error::${NO_PASSING_RUN}`);
  for (const problem of found.problems) error(`  - ${problem}`);
  return false;
}

/**
 * The gate over `argv` and `env`; returns the exit code. The commit is --sha, else GITHUB_SHA, else the checked-out one.
 * `gate` judges and `headCommit` finds the checked-out commit; a test replaces them.
 */
export function main(argv, env, { gate = runGate, headCommit = () => execFileSync("git", ["rev-parse", "HEAD^{commit}"], { encoding: "utf8" }).trim() } = {}) {
  const option = (flag) => (argv.includes(flag) ? argv[argv.indexOf(flag) + 1] : undefined);
  const sha = option("--sha") || env.GITHUB_SHA || headCommit();
  return gate({ tag: option("--tag") || env.GITHUB_REF_NAME, repository: env.GITHUB_REPOSITORY, sha }) ? 0 : 1;
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
  try {
    process.exit(main(process.argv.slice(2), process.env));
  } catch (error) {
    console.error(`::error::${error.message}`);
    process.exit(1);
  }
}
