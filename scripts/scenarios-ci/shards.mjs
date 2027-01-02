// The Linux shards: which scenarios each runs, and how its stack is made ready before them.
//   account: a first account exists before the scenarios begin (the ones that need a signed-in Weir); a shard without one starts them on a Weir
//            nobody has signed in to.
//   browser: a Chromium is started for them, as `world.browser`.
//   beside:  the services that run beside Weir (see with-deluno/shard.mjs), set up before the scenarios as `world.deluno`.
import { firstVisitAccount } from "./first-visit-account.mjs";
import { SCENARIOS as WEIR_ONLY } from "./weir-only.mjs";
import { WITH_DELUNO } from "./with-deluno/shard.mjs";
import { delunoDeletedBeforeCleaning } from "./with-deluno/deleted-before-cleaning.mjs";
import { delunoFailedRelease } from "./with-deluno/failed-release.mjs";
import { rowAbout } from "./with-deluno/failure-support.mjs";
import { delunoFilmHandoff } from "./with-deluno/film-handoff.mjs";
import { delunoOutcomes } from "./with-deluno/outcomes.mjs";
import { delunoRejectedRelease } from "./with-deluno/rejected-release.mjs";
import { delunoReleaseWithExtra } from "./with-deluno/release-with-extra.mjs";
import { delunoResend } from "./with-deluno/resend.mjs";
import { delunoStopWaiting } from "./with-deluno/stop-waiting.mjs";
import { delunoSeasonPack, delunoTvEpisode } from "./with-deluno/tv-handoffs.mjs";
import { workflowsFromDeluno } from "./with-deluno/workflows-from-deluno.mjs";

// A scenario is its function, or { run, logs: "since-start" } when the logs are judged from the start of the stack, not from the scenario's
// own start: the scenario is what signs in, so there is nothing to read before it. One that makes Weir fail on purpose adds { expectedLogs }: the
// rows it expects the logs to gain (those about the films made to fail), and any other warning or error still fails it.
const aboutItsFilm = (world) => rowAbout(world.failingFilms ?? []);
const WITH_DELUNO_SCENARIOS = {
  "workflows-from-deluno": workflowsFromDeluno,
  "deluno-film-handoff": delunoFilmHandoff,
  "deluno-release-with-extra": delunoReleaseWithExtra,
  "deluno-resend": delunoResend,
  "deluno-outcomes": delunoOutcomes,
  "deluno-failed-release": { run: delunoFailedRelease, expectedLogs: aboutItsFilm },
  "deluno-rejected-release": { run: delunoRejectedRelease, expectedLogs: aboutItsFilm },
  "deluno-stop-waiting": { run: delunoStopWaiting, expectedLogs: aboutItsFilm },
  "deluno-tv-episode": delunoTvEpisode,
  "deluno-season-pack": delunoSeasonPack,
  "deluno-deleted-before-cleaning": { run: delunoDeletedBeforeCleaning, expectedLogs: aboutItsFilm, ceilingMinutes: 20 },
};

export const SHARDS = {
  "weir-only": { account: true, browser: false, scenarios: WEIR_ONLY },
  "with-deluno": { account: true, browser: false, beside: WITH_DELUNO, scenarios: WITH_DELUNO_SCENARIOS },
  "weir-browser": { account: false, browser: true, scenarios: { "first-visit-account": { run: firstVisitAccount, logs: "since-start" } } },
};

/**
 * The shard and scenarios a name stands for. A shard's own name is all of it. `<shard>-waits` is the scenarios that wait out a grace period of
 * Weir's own (`ceilingMinutes`) and `<shard>-rest` the others, so the two can run side by side and no scenario is in neither or both.
 */
export function partOfShard(name, shards = SHARDS) {
  const [, shard, part] = /^(.*)-(waits|rest)$/.exec(name) ?? [];
  if (!shards[shard]) return { shard: name, includes: () => true };
  const waits = (id) => shards[shard].scenarios[id]?.ceilingMinutes !== undefined;
  return { shard, includes: part === "waits" ? waits : (id) => !waits(id) };
}

/** Every scenario with code, by catalogue id. */
export const allScenarios = () => Object.assign({}, ...Object.values(SHARDS).map((shard) => shard.scenarios));
