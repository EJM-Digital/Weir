# Weir releases

Each tagged release produces three deliverables:

1. a GitHub Release for the tagged source snapshot
2. a Windows desktop package (Velopack installer + delta update files)
3. a Docker image published to GitHub Container Registry

The Windows artifact is a desktop app with a .NET tray host and Velopack for delta updates. It is not a Windows service.

Weir is released under AGPL-3.0-or-later. Release artifacts are built from the tagged source tree and remain subject to that license.

## Version scheme

Weir uses plain SemVer, the same as Deluno: `X.Y.Z`, with `-rc.N` (or another pre-release name such as
`-beta.N`) on the end until the version is final. A fix raises the last number (`1.0.1`), a feature the
middle one (`1.1.0`), a breaking change the first (`2.0.0`). `1.0.0-rc.1`, `1.0.0-rc.2` and
`1.0.0` come in that order, and `1.0.0-rc.10` is newer than `1.0.0-rc.9`. Build metadata
(`1.0.0+abc`) is not accepted in a tag.

## Contract

There is no version-bump PR (#804): no file in the tree carries the release version. Every build
that ships (the Windows package, the Docker image) stamps its own version on the command line, taken
from the tag itself — `WeirVersion` in `apps/server/Directory.Build.props` is a fixed placeholder that
never changes. Cutting a release is:

1. Pick a commit on `main` whose `CI / ci-passed` run has already passed — normally just the current
   `main` HEAD, once its own push run is green.
2. Create user-facing release notes for the target tag and merge them to `main` as a normal PR:

   - Create `docs/release-notes/vX.Y.Z.md` (or `vX.Y.Z-rc.N.md` for a release candidate) using `docs/release-notes/TEMPLATE.md`.
   - Keep wording operator-friendly and focused on what changed for users.

   For a stable release, change only the notes file and `CHANGELOG.md`: the docs, README and
   `compose.yaml` show pinned versions as `X.Y.Z` and point at `latest`, so they never need editing.
   Until 1.0.0, no image carries `latest` for a new release candidate, so the Docker examples name the
   candidate itself: in the same PR, replace the previous candidate's version (for example
   `1.0.0-rc.1`) with the new one in `compose.yaml`, `docker/.env.example`, `README.md`,
   `docker/README.md`, `docs/docker.md`, `docs/install-docker.md` and `docs-site/docs`
   (`git grep -l <previous version>` lists them). At 1.0.0 they go back to `latest`. Touching `compose.yaml`,
   `Dockerfile`, `docker/**` or `packaging/**` makes CI run both package smokes, on the PR and again on
   `main`, and the release is not tagged until that run on `main` is green (it does not wait for one).

   This PR touches nothing under `apps/`, `packaging/` or `Dockerfile`, so `CI / ci-passed` on it and
   on its merge to `main` both finish in well under a minute (path-aware CI skips everything but the
   repository checks).

   Deluno's recordings of its talk with Weir must be of a Weir at most one release behind the one being released:
   `node scripts/check-recorded-freshness.mjs` reads the newest line of `CHANGELOG.md` (the release's, once this PR has added it),
   and the release's `validate` job runs it again with the tag. When it fails, run **Record Deluno and Weir** on GitHub
   (`gh workflow run record-deluno.yml --ref main -f images=pinned -f compare=true`, about 25 minutes), copy the artifact's
   `real-*.json` in as `apps/server/tests/fixtures/recorded/deluno-side/README.md` describes, run `node scripts/check-recorded-manifest.mjs --write --root apps/server/tests/fixtures/recorded/deluno-side`, and
   set the build in `apps/server/tests/fixtures/recorded/weir-builds-recorded.json`. The same goes for the databases and backups of published
   releases: `node scripts/check-release-fixtures.mjs` says which are missing, and **Release fixtures** makes them
   (`gh workflow run release-fixtures.yml --ref main -f versions="<the last release>"`). Start both as soon as a release is out,
   so that the next one does not wait for them.
3. For every tag, release candidates included, make sure Weir's scenario suite has passed on that exact commit or on an
   earlier one whose shipped files are the same ([Proof before tagging](#proof-before-tagging)), and record the pass.
   The release refuses to publish without it. There is no pass-through for a release candidate and no waiver
   (the owner, 11 Oct 2026, #954). Before tagging, `GITHUB_REPOSITORY=<owner>/<repo> node scripts/verify-golden-path-for-release.mjs --sha <commit> --tag vX.Y.Z`
   (with `GH_TOKEN` set) asks the release's own question and says which commit's pass it would use.
4. Create an annotated tag on that merge commit:

   ```bash
   git fetch origin
   git checkout main
   git pull origin main
   git tag -a vX.Y.Z -m "Weir vX.Y.Z"
   git push origin vX.Y.Z
   ```

5. Pushing `v*` triggers `.github/workflows/release.yml`. Its `ci-passed` job confirms `CI` already
   passed on that exact commit (`scripts/verify-ci-for-release.mjs`) instead of re-running it, its
   `golden-path` job confirms the scenario suite passed on it too, for a release candidate as for a stable release
   (`scripts/verify-golden-path-for-release.mjs`), and
   `windows-smoke` validates the tag itself is a well-formed `X.Y.Z` or `X.Y.Z-rc.N` version
   (`scripts/check-release-version.mjs`) before stamping it onto the server, the tray, the Windows
   package and the Docker image.
6. The release workflow requires `docs/release-notes/<tag>.md` for the tag and publishes that file as the GitHub Release body.

### Proof before tagging

Green tests have shipped bugs that only showed when the product was used (a pause that did not pause, seeding
originals deleted, a file cleaned twice). So a release is proven before its tag, release candidates included, and nothing is published
without the proof (the owner, 7 and 11 Oct 2026, #903 and #954). Since 2 Jan 2027 the proof is two things:

1. **GitHub's own tests, on the same code.** Every scenario of the suite runs in CI, on Linux with a real Deluno and real download clients and
   on Windows with the real installer, tray and disks ([where each one runs](exec-plans/active/PLAN-SCENARIOS-IN-CI.md)). The release's `ci-passed`,
   `windows-proof` and `deluno-proof` jobs each refuse a tag without a passing run.
2. **The installer check, on the exact build.** `scripts/scenarios/Invoke-InstallerCheck.ps1` takes the installer that carries the release's version
   and uses it on a clean Windows VM on the releaser's own PC: installed over the newest published release, then installed alone. It records the
   result as the `golden-path` commit status, and the release's `golden-path` job refuses a tag without a passing one.

**What changed on 2 Jan 2027 (the owner).** Until then the `golden-path` status came from the whole suite on the golden VM, with Deluno installed
beside Weir, about 3 hours on a machine of its own. Every one of those scenarios had moved into CI, so the owner decided that CI plus the installer check is enough for
every release. What is given up: no run has Deluno and Weir installed side by side on one Windows machine any more. Deluno's
own suite still does that for Deluno's releases. The full suite still works and its pass still counts ([below](#the-scenario-suite)). 1.0.0 went out without either
run, by the owner's decision, and the gate names it in `OWNER_DECISIONS`.

#### The installer check

| Round | What happens | Scenarios |
| --- | --- | --- |
| Update | Weir is removed from the VM, the newest published release is installed and used, and the build under test is installed over it while it runs | `update-over-installed-weir` |
| Fresh | Weir and its data are removed again, and the build under test is installed alone | `fresh-install`, `first-visit-account`, `weir-only-film`, `process-again`, `pause-resume`, `deleted-queued-file`, `update-requests` |

They are the suite's own scenarios, unchanged, each with its log check; the table [below](#the-scenario-suite) says what each proves.

Once, set a VM up: Windows with Microsoft Edge and internet access, an administrator who is signed in to the desktop, a file `C:\weir-installer-check-vm.txt` inside it (the check
wipes Weir from the VM and touches nothing without that file), and the administrator's credential saved on the host with
`Get-Credential | Export-Clixml <file>`. Then, for each release, from an elevated PowerShell on the Hyper-V host, with the build from
step 1 below:

```powershell
./scripts/scenarios/Invoke-InstallerCheck.ps1 -VmName <vm> -CredentialFile <file> `
  -InstallerPath .\weir-build\Weir-win-Setup.exe -PreviousInstallerPath <the newest release's Weir-win-Setup.exe> `
  -Version 1.0.1 -CommitSha <the 40-character SHA that will be tagged>
```

It takes a few minutes. All eight passed: `golden-path` is set to `success`, with a description such as `Installer check passed: 8 of 8, 1.0.1+abc1234`. Anything else
sets `failure`, which withdraws an earlier pass. The record, with each scenario's evidence and Weir's logs, is kept in `artifacts/installer-check-<version>-<short sha>/`.

#### A pass carries over

A pass on a commit X counts for a later tagged commit Y when nothing that ships changed between them (the owner,
16 Oct 2026; Deluno applies the same rule). The run proves the build, so a commit that changes only tests, scripts, docs
or test-only CI files is the same build and does not need the run again. All of these must hold:

- X is an ancestor of Y, and X is the nearest commit before Y that has any `golden-path` status. A failure on a commit
  in between, or on Y itself, is the answer; an older pass never covers over it.
- No file that ships differs between X and Y. `scripts/release/shipped-paths.mjs` is the one rule, used by the release's
  `golden-path` job and by the pre-tag check above. A shipped file that changed and changed back is not a difference.
- The pass was run for the version being tagged: its status description ends in `<version>+<short sha>`, as
  `Invoke-InstallerCheck.ps1` and `Invoke-WeirScenarios.ps1` write it, and the version must be the tag's. Weir takes its version from the tag when it
  builds, so a pass run as `1.0.0-rc.18` does not cover a `1.0.0-rc.28` build. A change to
  `apps/server/Directory.Build.props`, where the version placeholder and every build rule live, is a shipped change too.

What ships is what the Windows installer and the Docker image are built from:

- the server: `apps/server/src/**` and the solution-level build files `apps/server/Directory.Build.props`,
  `Directory.Packages.props`, `global.json`, `NuGet.Config` and `.editorconfig`;
- the web app: `apps/web/**`, except its tests (`*.test.*`, `src/test/**`), its `README.md`, `.env.example`, lint and
  dead-code settings, the audit exceptions and the two dev-server scripts; and `scripts/dev-ports.json`, which its build reads;
- the Windows tray: `apps/tray/Weir.Tray/**` and the tray's `Directory.Build.props`, `Directory.Packages.props`,
  `NuGet.Config` and `.editorconfig`;
- the Windows package: `packaging/windows/**`, and the scripts it runs: `scripts/prune-release-feed.mjs`,
  `find-previous-release.mjs`, `semver.mjs` and `pinned-download.mjs`;
- the Docker image: `Dockerfile`, `.dockerignore`, `docker/entrypoint.sh` and `.node-version`;
- the workflows and actions that build or package what ships: `.github/workflows/release.yml`,
  `.github/workflows/ci-packaging.yml` (the reusable workflow behind the Windows package the scenario suite installs and the
  Docker candidate) and the composite actions those builds use, `.github/actions/apt-fail-fast` and
  `.github/actions/setup-ffmpeg-linux`.

Everything else does not ship: the test projects and tools, solution files, docs, release notes, `compose.yaml`, the
other scripts, and the workflows and actions that only test or check (`ci.yml`, which only decides when
`ci-packaging.yml` runs and passes it the version, `ci-contract.yml`, `ci-stress.yml`, `audit.yml`, `codeql.yml`,
`docs.yml`, `setup-real-media-tools`). Test helpers that sit beside source files count as shipped, to be safe. A pass is carried over at most 100 commits back.

When the release uses a carried pass its log says so and why: `PASS (carried over): "golden-path" is success on <X>, an
earlier commit`, then `Between <X> and <Y>: only tests, scripts, docs or CI files changed (5 files), so no file that ships
changed, and the pass was run for 1.0.0-rc.18. That pass is reused for this tag.`, then the pass's own description and
evidence link. When it cannot, the refusal names the first reason: the shipped file that changed (and the commit it
stopped at), the failed or other-version pass it found, or that history is missing. The `golden-path` job checks out the
full history for this (`fetch-depth: 0`), and `check-release-workflow-gates.mjs` keeps it that way.

#### The scenario suite

The full run on the golden VM. Since 2 Jan 2027 a release does not need it; its pass counts as the `golden-path` status just as the installer check's does.

`scripts/scenarios/Invoke-WeirScenarios.ps1` is the same shape as Deluno's `Invoke-GoldenPath.ps1` (PowerShell remoting to
the Hyper-V host, PowerShell Direct into the VM, the same two credential files), so the Deluno session runs both suites in
one VM round. It runs three phases, **in this order**:

1. **Update, first, with no restore,** on the VM with Deluno set up and Weir installed by Deluno's picker (the previous
   release, running). It installs the build under test over that Weir and checks what survives (every Activity entry, paged,
   unchanged). It leaves a note of the moment the build under test began answering.
2. **WithDeluno, next, with no restore,** on the VM exactly as Deluno's suite leaves it, with the key file for Deluno's API
   in the VM. It puts Deluno into the state it needs through Deluno's API (a library that refines before import with Weir as
   its processor, and one real hand-off when the build under test has none) and follows what Deluno really did through the
   build under test.
3. **Fresh, last:** the clean checkpoint is restored (it has no Deluno, which is why this phase is last), the build under
   test is installed alone, and the scenarios that need no manager run.

**Deluno's hand-offs must be made while the build under test is the Weir installed.** A hand-off the previous release
handled says nothing about the build, and the Deluno scenarios judge only hand-offs made after the build began answering (a
hand-off made earlier is counted, not judged; with none made later the run makes one itself, see below). So in a combined round the Deluno session installs Weir with its picker, then the suite is run twice:

```powershell
# 1. Right after Deluno's suite installed Weir with its picker, before it sends any film (leave the Weir login file first):
./scripts/scenarios/Invoke-WeirScenarios.ps1 -RigHost <host> -InstallerPath .\weir-build\Weir-win-Setup.exe `
  -Version 1.0.0-rc.28 -CommitSha <the 40-character SHA that will be tagged> -Phases Update
# 2. After Deluno's suite has made its hand-offs (leave the Deluno key file and the Weir login file again):
./scripts/scenarios/Invoke-WeirScenarios.ps1 -RigHost <host> -InstallerPath .\weir-build\Weir-win-Setup.exe `
  -Version 1.0.0-rc.28 -CommitSha <the same SHA> -Phases WithDeluno,Fresh
```

Deluno's `Invoke-ScenarioSuite.ps1` does both through `-AfterSetupScript` (a script that runs `-Phases Update`) and `-AfterSuiteScript` (one that runs
`-Phases WithDeluno,Fresh`). It leaves the Weir login file and the key for the second only when its run is the whole suite or includes its
last VM group (`github`), so a shorter round is `-Groups install,films,github`; without that group the WithDeluno scenarios are not
applicable and the status stays pending. Run on their own, on a VM that Deluno's suite did not just set up, the Update and WithDeluno phases fail.

Both invocations write into the same `artifacts/weir-scenarios-<version>-<short sha>/` folder (a full run has no time in its folder name, so its invocations merge), and the record merges every
phase found there; the `golden-path` status is set by the invocation that completes the record (or by either one as soon as
a scenario fails). With no `-Phases` all three run back to back, which is the right way to try the suite but cannot pass: the
hand-offs Deluno made earlier were the previous release's.

A phase that goes wrong (the VM stops answering, the scenario task dies) is recorded as cut short with what it had done
copied back, and the next phase still runs. Each scenario inside a phase gets its own verdict.

No secret is ever passed on a command line or carried between sessions; every secret is read only inside the VM, and the
orchestrator only passes paths. `-DelunoUrl` (default `http://127.0.0.1:7879`) is where Deluno is looked for in the VM.
`-DelunoKeyFileInVm` (default `C:\golden\deluno-weir-scenario-key.txt`, a path inside the VM) is a file of **one line: a
`read,imports,write` Deluno API key and nothing else**, which the Deluno session writes there; the suite reads it in the VM session
and deletes it. The `write` scope is for setting Deluno up: a library that refines before import with Weir as its processor
(`PUT /api/libraries/{id}/workflow`), the film to grab and the grab. A key without it is refused by Deluno, and that refusal
fails the scenario that needed it. If the file is not there, a Deluno with no account gets a throwaway one and a minted key;
otherwise the Deluno scenarios are recorded not-applicable with the reason (there is no Deluno to ask). `-WeirLoginFileInVm` (default `C:\golden\weir-scenario-login.txt`,
two lines: user name, then password) is only for a Weir that already has an account the run did not make (Deluno's Connect Weir
makes one); a Weir with no account gets the run's own. Both files are read and deleted inside the VM. `-SourceFilm <path>`
drops a real film (Big Buck Bunny, Creative Commons) in instead of the one the run makes with Weir's own FFmpeg, `-NoStatus`
keeps the record without setting the status, and `-WhatIf` lists the run, in order, and the scenarios and touches no machine.
`Run-WeirScenarios.ps1 -Plan` prints the scenarios alone.

Each scenario drives the installed Weir through its real HTTP API and its real tray files (the pause request, the
update-check and download flags, the pre-update copy request), and Deluno through its own API, with real media, and says what
it does and what passes. The run keeps both apps' logs and writes `scenario-<version>-<sha>.md`, one line per scenario, in
`artifacts/weir-scenarios-<version>-<short sha>/`, beside each scenario's evidence, Weir's server and tray logs, Deluno's logs
when Deluno is installed, and Weir's request log.

**The pass record needs all three phases and every scenario.** Success is set only when every scenario passed. A scenario whose
preconditions are not met (no Deluno answering, no key file, a Weir whose login was not left) is recorded not-applicable with the reason, and a run with any of them sets `pending`, not success, so a release
cannot pass without the real-Deluno scenarios. A failure, or a run cut short after tests began, sets `failure`.

| Phase | Scenario | What it proves |
| --- | --- | --- |
| Update | An update over the Weir Deluno installed | Once Deluno's picker, if its install log shows one at work, has said it is done, the build under test installed with `Setup --silent` over the running picker-installed Weir brings it back by itself on the right version and commit; the account, a workflow and every Activity entry from before (all of them, paged, unchanged) survive; the copy saved before the update exists when the database changed; the updated server saves the tray's requested copy; a film is cleaned afterwards. |
| WithDeluno | Workflows set up from Deluno | With the key from the key file, Weir's workflows are linked to the Deluno in the VM with its folders and the folder chain is ready; a Deluno with no library set to refine before import is set up through its own API first (the record shows the library), and Deluno refusing that fails the scenario. |
| WithDeluno | A film Deluno handed over | Every completed film hand-off Deluno made after the build under test began answering shows in Weir as processed with Deluno's imported answer recorded against it. With none made after the build began, the run makes one: a release folder offered from the VM as a torrent, grabbed by Deluno, downloaded by its client and handed to Weir, and the record shows it. |
| WithDeluno | A release with a small extra | A release the build under test took, whose folder in the download client still holds a film and a video file under the workflow's minimum size: the film is cleaned, the extra is still in the client's folder, Weir wrote nothing for it, and Weir never saw it or left it alone as skipped; nothing in the workflow is failed or rejected. Deluno leaves such an extra out of the hand-off, and must leave the release in the client's completed folder until the scenarios have run. |
| WithDeluno | A hand-off sent again from Deluno | Deluno's own send-again of an imported outcome really sends it (a new attempt) and is recorded delivered or settled, never refused, and Weir keeps its one answer and raises no failure. |
| WithDeluno | What Deluno was told about every outcome | No outcome is pending, refused, never received or given up on, except a hand-off that handed no file back (Weir was down for it), which Deluno closes as not-imported and given-up with nothing owed and says so; for the hand-offs the build under test took, Deluno's and Weir's answers for each file agree. |
| Fresh | Fresh install | `Setup --silent` exits 0; the installed build reports the version and commit under test; the tray and server run; the server listens on this PC only; no window opens. |
| Fresh | First visit and account creation | A brand-new Edge profile lands on account creation, then (once the account exists) on sign-in; neither ever says a session expired. |
| Fresh | A film dropped into a Weir-only workflow | A film with three audio languages and two subtitle tracks dropped in a watched folder is cleaned: the video and the English audio kept, the rest removed, the original and its `.nfo` untouched. |
| Fresh | Process again | The answer is "Weir already cleaned this file, so it skipped it", Activity says "Skipped: already done", and no second output or job appears. |
| Fresh | Pause and resume from the tray | The tray's pause-request file pauses Weir; a film dropped in during the pause is found and held with nothing cleaned, written or removed; the resume request runs it once; Activity shows both by the tray. |
| Fresh | A deleted file that was waiting | A file deleted while Weir waits for it to settle becomes "no longer there", never a failure, with no warning in the log. |
| Fresh | The update buttons | Check for updates and Download update reach the real tray, which takes each flag and brings the update state to an answer. |

**Every scenario ends with the log check.** There is no scenario of its own for the logs: when a scenario has passed, the suite compares the warnings
and errors on System > Logs, in Weir's server log file and in the tray log with those that existed when that scenario began, and the scenario fails
if any new one is not named in the suite as caused on purpose. So what a scenario is judged on is what it and the Weir under it wrote, whichever scenarios
ran before. The log files are noted before the scenario does anything (a start of Weir inside it is judged); System > Logs is noted when the scenario
first has a session, and a scenario that begins with no account (the first visit) counts what Logs holds when it ends. The Fresh install scenario has no
account to read System > Logs with, so it is judged on the two log files, and the next scenario with a session reads the page.

**Every scenario runs alone.** The owner's rule is that when a bug is found, only the scenario that found it is run again. `-Scenarios <ids>`
(comma separated; `*` and `?` stand for any text; a mistyped id is an error naming the nearest ids) runs only those scenarios, each on its own:

```powershell
./scripts/scenarios/Invoke-WeirScenarios.ps1 -RigHost <host> -InstallerPath .\weir-build\Weir-win-Setup.exe `
  -Version 1.0.0-rc.28 -CommitSha <the 40-character SHA> -Scenarios process-again
```

A Fresh scenario restores the clean checkpoint, then makes what it needs itself (`Initialize-FreshScenario`): it installs the build under test when
it is not there and starts it, signs in (creating the account when Weir offers to; a Weir that has an account the run does not hold is set back to
having none, its data folder moved aside), and makes the workflow it uses, named for the run, in folders named for the run, so running it again on the
same machine is never refused as a duplicate. The first visit asks for no account (`Ensure-FreshWeir -NoAccount`). The Update and WithDeluno
scenarios run on the VM as Deluno left it (they need Deluno's state), so no checkpoint is restored for them. `-Scenarios` with `-Phases` is for
scenarios inside those phases only. A run of chosen scenarios keeps its record in `weir-scenarios-<version>-<short sha>-only-<ids>-<yyyyMMddTHHmmssZ>` (the UTC time
the run started, so running the same scenarios again never overwrites the first record; with `-OutDirectory` the folder has no time, and a
second run into the same `-OutDirectory` replaces the first), which lists every other scenario as not chosen; it sets no `golden-path`
status and is never a pass for the tag. Only a full run of all three phases passes.
After the restore the run waits (one 15-minute deadline) until the host reports the VM's Heartbeat integration service healthy and PowerShell Direct
runs a command: a restored checkpoint answers once while its integration services reconnect, then drops the next call. The setup steps that follow
(clearing the scripts folder, copying the scripts, installer and film with their hash checked, registering and starting the task) are tried again,
up to five attempts ten seconds apart and each logged with its error, when the PowerShell Direct link itself failed ("Starting a command on the remote
server failed", `PSRemotingTransportException`); any other error fails at once, and a scenario's own steps are never retried.
`scripts/scenarios.test.mjs` fails when a scenario reads state another scenario made or names another scenario.

**Running the same scenarios a second time on the same machine.** Run them once (the Fresh phase restores the clean checkpoint), then again
with `-NoRestore`, which skips the restore, starts the VM if it is off, waits for PowerShell Direct, and runs the same scenarios on what the
first run left. It needs `-Scenarios` (a run that restores nothing is never a pass for the tag), and the record says the checkpoint was not
restored. It prints the Weir version it finds on the VM, and refuses to run when that is not the build under test (the version and the commit)
unless `fresh-install` is among the chosen scenarios, because nothing else would install the build and the scenarios would judge an older Weir:

```powershell
./scripts/scenarios/Invoke-WeirScenarios.ps1 -RigHost <host> -InstallerPath .\weir-build\Weir-win-Setup.exe `
  -Version 1.0.0-rc.28 -CommitSha <the 40-character SHA> -Scenarios process-again -NoRestore
```

**Combining a full run with the re-runs of what it failed (the owner, 17 Oct 2026).** A full run that fails only on harness or
timing problems, where the fix touches no file that ships (`scripts/release/shipped-paths.mjs`), still counts as the gate together with
the failed scenarios re-run alone and passing on the same build (same version and commit). Any fix to a file that ships still needs a full
run. Every record names the commit its scenario scripts ran from (the `Scripts commit` line; a working tree with changes reads
`<sha>+uncommitted` and cannot be combined). Give `scripts/combine-golden-path-records.mjs` the full run's record and then each re-run's, in the
order they ran (the last re-run of a scenario decides), from a clone that has those commits:

```bash
node scripts/combine-golden-path-records.mjs <full run record> <re-run record>... [--evidence-url <url>] [--no-status]
```

It refuses, saying why and leaving the `golden-path` status as it was, unless: the first record is a complete full run that did not pass
everything; every other record is a run of chosen scenarios made for the same version and build commit; every scenario the full run did
not pass has a re-run, and its latest re-run passed; and no file that ships differs between the commit the scenario scripts ran from in
the full run and in each re-run. Then it writes one combined record (`scenario-<version>-<short sha>-combined.md`, beside the full
run's), which lists the full run, each re-run and, for every scenario, which record its result came from, and only after that sets
`golden-path` to success on the build commit, with a description that says it was combined and still ends in `<version>+<short sha>`, so
the release gate reads it like any other pass. `--no-status` writes the record and sets nothing.

Hand-offs cannot be made by a script: one starts when a download finishes in one of Deluno's clients, so the Deluno scenarios
follow the real hand-offs Deluno's own suite made, from both ends, and drive what Deluno does offer (its send-again). The
hand-off path through Weir's intake webhook is covered by the contract suite.

Every scenario is real or it is not there: a check that cannot fail is removed, an intermittent failure is a bug until its
root cause is found (the owner, 11 Oct 2026), and a failure is fixed with a test that does what the scenario did.

**1. Get the exact commit's build.** CI builds the Windows package for any commit without a tag and keeps it for
7 days as the workflow artifact `weir-windows-<short sha>` (the first 7 characters of the commit), holding
`Weir-win-Setup.exe` and `Weir-win-Portable.zip`.

- A push to `main` builds it when the change touched code, packaging or a workflow. A commit that changed only
  documents or release notes (which is what a release commit normally is) builds nothing, and neither does a pull
  request run. To build any commit or branch, run CI by hand, which skips nothing. For the golden path, give it
  the release the commit is meant to become:

  ```bash
  gh workflow run ci.yml --repo EJM-Digital/Weir --ref main -f version=1.0.0-rc.4
  ```

  `--ref` takes a branch or a tag; for a commit that no branch points at, push a branch at it first.
- Find the run, check it is for the commit you mean, and download it:

  ```bash
  gh run list --repo EJM-Digital/Weir --workflow ci.yml --commit <full sha> --json databaseId,event,conclusion
  gh run view <run id> --repo EJM-Digital/Weir --json headSha
  gh run download <run id> --repo EJM-Digital/Weir -n weir-windows-<short sha> -D weir-build
  ```

- Given a version, the build reports that version with the commit as build metadata, such as
  `1.0.0-rc.4+abc1234`: in `Weir.exe --version`, in System › About, and in the capabilities answer Deluno shows.
  The golden-path record names it. Update checks ignore the `+abc1234` part, so the build counts as the release
  itself. Without a version, or on a push, it reports `0.0.1-dev`, the placeholder in
  `apps/server/Directory.Build.props`. Either way the artifact's name and its run's `headSha` tie it to the
  commit, and it is never published.

**2. Run the installer check on it** ([above](#the-installer-check)). The full suite can be run instead: it runs on the Hyper-V Windows VM around Deluno's suite, with this
build's `Weir-win-Setup.exe` made from the commit being tagged: first the build is installed over the Weir Deluno's picker
installed (before Deluno's suite sends any film), then, once Deluno's suite has made its hand-offs, the Deluno scenarios run on
the VM as it was left, then (after the saved clean checkpoint is restored) the scenarios on the clean machine. It runs unattended.
The rig stays the long-running real-data box and is not the golden path.

**3. The checklist.** [golden-path.md](golden-path.md) is the shared checklist for both products, the same word for word
in Deluno, and the Deluno session still works through it on the same VM for Deluno's own gate. The scenarios automate
the Weir lines of it (the real path through Weir, pause and repeats, Logs); what gates a Weir tag is the recorded run, not a
ticked list.

**4. Record the result.** A pass sets a commit status named `golden-path` on the full SHA, as
`Invoke-InstallerCheck.ps1` and `Invoke-WeirScenarios.ps1` do at the end of the run. What the full suite sets:

```bash
gh api repos/EJM-Digital/Weir/statuses/<full sha> \
  -f state=success -f context=golden-path \
  -f description="Weir scenarios passed: 13 of 13, 1.0.0-rc.28+abc1234" \
  -f target_url="https://github.com/EJM-Digital/Weir/issues/<n>#issuecomment-<id>"
```

A run that fails is recorded the same way with `state=failure`. The newest status for the context is the one that
counts, so a later failure withdraws an earlier success. A status belongs to the commit it was set on. A fix made after
a failed run is a new commit and needs its own run, unless the fix changed only tests, scripts, docs or CI. When that fix changed no file that ships and the run failed only on harness or timing problems, the failed
scenarios re-run alone and passing on the same build are enough ([combining](#the-scenario-suite), below). A commit that
changes only the release notes keeps the pass of the commit before it ([A pass carries over](#a-pass-carries-over)).

**5. The release checks it.** The `golden-path` job in `release.yml` (`scripts/verify-golden-path-for-release.mjs`)
passes only when the tagged commit's newest `golden-path` status is `success` or, failing that, the nearest earlier
commit's pass counts for it ([A pass carries over](#a-pass-carries-over)), for a release candidate exactly as for a
stable release. It does not wait, and nothing can skip it (`scripts/check-release-workflow-gates.mjs` refuses an `if:` on it).
Without one the release stops there, before anything is published, with: "This commit has no passing golden-path run. Run
Weir's installer check on this exact build (see docs/release.md), then re-run the release." Record the result, then re-run the
release's failed jobs.

### Cutting a release candidate

A release candidate is cut exactly like a release, with a pre-release tag:

```bash
git tag -a v1.0.0-rc.1 -m "Weir v1.0.0-rc.1"
git push origin v1.0.0-rc.1
```

The release workflow handles it end to end:

- the GitHub Release is published as a **pre-release** (`prerelease: true`), so it never shows as "Latest" on
  the Releases page; a plain `vX.Y.Z` tag publishes a normal release
- the Windows package, the server, the tray and the Docker image all carry `1.0.0-rc.1`
  (`WeirVersion.Resolve` keeps the pre-release part; .NET's numeric assembly version is `1.0.0.0`, and the
  full text is the informational version)
- the Docker image is tagged `1.0.0-rc.1` and nothing else: a release candidate moves no moving tag, so `latest`
  and `major.minor` (`1.0`) first appear with the stable `1.0.0`, and a later release candidate never
  replaces the image people run by default. Pull a release candidate by its version tag
- the Windows delta is built against the newest published release that is older than this one
  (`scripts/find-previous-release.mjs`), release candidates included, so `rc.2` is a delta from `rc.1` and
  `1.0.0` from the last `rc`. With nothing older published, only the full package is produced

After the release candidates comes `1.0.0`, then `1.0.1` for fixes, `1.1.0` for features and `2.0.0` for
breaking changes.

### Which version an install is offered

Weir's own update check reads the public release feed (`https://github.com/EJM-Digital/Weir/releases.atom`) and
offers the newest release by SemVer precedence, skipping drafts. An install running a pre-release is offered
pre-releases and stable releases; an install running a stable version is offered stable releases only. The feed
has no pre-release flag, so a release is a pre-release when its tag has a pre-release suffix (`-rc.1`). The
tray's Velopack update source follows the same rule: it takes the newest tag from the feed and reads
`releases.win.json` and the packages from that release's `releases/download/<tag>/` folder.

Neither the feed nor the download folder counts against GitHub's API allowance (60 an hour without a token,
shared by every Weir, tray and other GitHub client on a network, and a conditional request that answers 304
still costs one). The API's release list (not `/releases/latest`, which never returns a pre-release) is asked
only when the feed cannot be read; if GitHub is limiting the network by then, System › About says when Weir
will check again. Docker installs are never updated in place: System › About names the newest tag and the pull
command.

Local Docker is not required for this release path. Docker build, publish,
manifest verification, and container smoke testing all run on GitHub-hosted
Actions runners.

## What the release workflow does

The `Release` workflow:

- **`ci-passed`**: confirms that `.github/workflows/ci.yml` passed on the exact tagged commit
  (`scripts/verify-ci-for-release.mjs`), instead of running those tests a second time. It accepts
  only a `push` run on `main` or a manual run, judged by its latest attempt, in which the server
  build and tests (Linux and Windows), the web checks and every required contract area actually
  ran and passed; a job the path filter skipped does not count. It does not wait: a tag made
  while CI is still running fails at once, and the fix is to wait for CI and re-run the release.
  If no run proves the commit (the tag is on a commit that never ran CI, CI failed or was
  cancelled, or a push to `main` skipped the tests because nothing they cover changed), it fails
  with the fix: run the full CI on the tag, wait for it, then re-run the release's failed jobs:

  ```bash
  gh workflow run ci.yml --ref vX.Y.Z
  ```

- **`windows-proof`**: confirms that the CI a pull request skips has passed. The Windows legs of the contract suite and the
  Windows scenario shards must have passed in `ci.yml` (a push to main, the nightly run or a manual run) on the tagged commit
  or an earlier one with the same shipped files (`scripts/verify-heavy-ci-for-release.mjs`, [`ci-cost.md`](ci-cost.md)). It
  neither waits nor can be skipped. When it fails it prints the command that makes the proof:
  `gh workflow run ci.yml --ref vX.Y.Z`. Mutation testing is not part of the release: it runs weekly and by hand and
  never gates a tag ([`coverage/mutation.md`](coverage/mutation.md)).
- **`deluno-proof`**: the same for the scenarios with a real Deluno. A pull request with release notes runs them, and the merge
  carries that pass to `main` when the files are the same, so a release prepared that way needs no extra run.

- **`golden-path`**: for every tag, release candidates included, confirms Weir's scenario suite passed on the exact tagged
  commit (the newest commit status with the context `golden-path` is `success`) or on an earlier commit with the same
  shipped files and the same version ([A pass carries over](#a-pass-carries-over))
  (`scripts/verify-golden-path-for-release.mjs`). It reads statuses only, does not wait, and cannot be skipped. See
  [Proof before tagging](#proof-before-tagging).

- **`validate`**: what CI cannot have checked. The release notes file exists, the release gate
  ordering holds, a NuGet vulnerability scan as of today, the E2E smoke, and the production web
  build published as `weir-web-dist.zip`
- builds the Velopack Windows package on `windows-latest`
- publishes `weir-web-dist.zip`
- builds a local, unpushed Docker release candidate
- runs the complete packaged browser/API audit against that candidate, including
  a mounted disposable Processing file that must pass through byte-identically into
  the processed tree before its watched source is removed, and uploads screenshots
  plus JSON evidence
- **`publish-windows`**, once `ci-passed`, `golden-path`, `validate` and `windows-smoke` have passed:
  - when the repository variable `ATTEST_PROVENANCE` is `true`, records a signed provenance attestation for the
    release files (the Windows files and `weir-web-dist.zip`)
  - creates the GitHub Release from `docs/release-notes/<tag>.md` as a draft, attaches those files, checks the draft
    holds each one at its size, and only then publishes it (`scripts/publish-release.mjs`). Releases on this repository are
    immutable once published, so nothing can be attached afterwards; a published release that is missing files cannot be
    repaired and needs a new tag. A run that failed part-way leaves a draft, which re-running the workflow finishes.
- **`publish-docker`**, once `ci-passed`, `golden-path`, `validate`, `docker-candidate` and `docker-arm64` have passed:
  - builds and pushes Docker tags for linux/amd64 and linux/arm64:
    - `ghcr.io/<owner>/<repo>:X.Y.Z` (the git tag is `vX.Y.Z`; the image tag drops the `v`, and a pre-release keeps its suffix: `1.0.0-rc.1`)
    - the image carries its provenance and an SBOM from the build
  - when `ATTEST_PROVENANCE` is `true`, records a signed provenance attestation for the pushed image's digest
    (the multi-architecture manifest list, kept in ghcr beside the image)
  - verifies the published Docker manifest resolves
  - runs the published Docker image and waits for `/health`
  - only then moves the moving tags `ghcr.io/<owner>/<repo>:X.Y` and `:latest` to the version's image, and
    only for a stable release: a release candidate moves neither

Everything before the two publish jobs runs at the same time. The publish jobs do not wait for each other: a slow
or failed Docker build never holds back the GitHub Release that installed Weirs update from, and either job can be
re-run alone (`gh run rerun <run id> --job <job id>`). Only `publish-windows` has `contents: write`, and only
`publish-docker` holds registry credentials and `packages: write`. The registry login and Docker push occur only
after the CI proof, the release checks, the unpushed candidate's complete live audit and the arm64 build have passed,
and the GitHub Release is created only after the CI proof, the release checks and the Windows package have passed
(`scripts/check-release-workflow-gates.mjs` enforces this).
The published image is rebuilt from the candidate jobs' cached layers. A failed screen, API check, browser console error, page
error, failed request, bad response, changed pass-through output, or incomplete
source cleanup therefore stops the release before the versioned image or a
moving tag is published. The Windows package smoke runs the same real pass-through
lifecycle against the packaged executable and bundled FFmpeg.

`VITE_SUPPORT_URL` is a Vite build-time variable. Official releases should set the GitHub Actions repository variable `VITE_SUPPORT_URL` to `https://github.com/sponsors/jampat000` so the production frontend and packaged Windows installer include the Support section of **System › About**. If that variable is missing, release builds still succeed, and production hides the Support section.

## Registry authentication

The release workflow publishes GHCR images, in `publish-docker`, with the repository `GITHUB_TOKEN` and
`packages: write` permission. No personal access token is required for normal releases, and no
workflow reads a `GHCR_TOKEN` secret.

## Timeouts, permissions and concurrency

- **Every job has a `timeout-minutes`**, about two to three times its slowest recent successful run
  with a floor of 10, so a hung job fails in minutes instead of holding a runner for the six-hour
  default. The release's `ci-passed` and `golden-path` jobs have 10: they only ask GitHub about the tagged commit and do not
  wait for anything. Raise a limit in the same change that makes a job genuinely slower.
- **Every workflow starts at `permissions: contents: read`.** A job adds only what it needs: `changes`
  adds `pull-requests: read`; the release's `ci-passed` adds `actions: read` and its `golden-path` adds `statuses: read`; CodeQL's `analyze` adds `security-events: write`; `publish-windows` alone adds `contents: write`,
  `publish-docker` alone adds `packages: write`, and both add `id-token: write` and `attestations: write`.
- **A release is never cancelled once started.** `release.yml` serialises runs per tag with
  `cancel-in-progress: false`: a second run for the same tag waits for the first, so a publish job cannot be
  stopped between pushing the image and moving the moving tags, or part-way through creating the GitHub Release. Pull request runs of `ci.yml`,
  CodeQL and the docs build do cancel when superseded; a push to `main` never does.
- **Dependabot is security-only.** `.github/dependabot.yml` sets `open-pull-requests-limit: 0` for every
  ecosystem, so there are no routine version pull requests; Dependabot security updates still open them.

## Release artifacts

| Deliverable | Meaning |
|-------------|---------|
| `Tag + source tree` | Canonical source snapshot for the release. |
| `weir-web-dist.zip` | Static production build of `apps/web/dist`. The Weir server is still required. |
| `Weir-win-Setup.exe` | Windows desktop installer (Velopack) with .NET tray host, bundled .NET server (`server\WeirServer.exe`), bundled web UI, bundled FFmpeg, and delta update support. |
| `ffmpeg-*.zip`, `ffmpeg-*.tar.xz`, `mkvtoolnix-64-bit-*.zip`, `ffmpeg-source-*.tar.gz`, `ffmpeg-build-scripts-*.tar.gz`, `mkvtoolnix-source-*.tar.xz` | The exact third-party archives the release was built with (listed in `SHA256SUMS.txt` with everything else). Upstream prunes old files (BtbN keeps a dated build for about two weeks), so a later build that finds a pinned archive gone takes the copy from the newest Weir release that has it, and checks it against the same pinned SHA-256 (`packaging/windows/pinned-download.ps1`, `scripts/pinned-download.mjs`). The Velopack feed and the update check ignore them. |
| `ghcr.io/<owner>/<repo>:X.Y.Z` | Versioned all-in-one container image (linux/amd64 and linux/arm64), with a signed provenance attestation when the repository variable `ATTEST_PROVENANCE` is `true` (`gh attestation verify oci://ghcr.io/<owner>/<repo>:X.Y.Z --repo <owner>/<repo>`). |
| `ghcr.io/<owner>/<repo>:X.Y` and `:latest` | Moving tags for the newest stable container image. A release candidate publishes only its version tag. |

## Windows package

The Velopack-based Windows package is the supported Windows release artifact. Release builds produce a setup exe, full nupkg, and delta nupkg under `dist/windows/releases/`.

The delta nupkg is built by `packaging/windows/build-velopack.ps1 -PreviousReleaseRepoUrl <repo>
-PreviousReleaseVersion <X.Y.Z or X.Y.Z-rc.N>`, which downloads that GitHub Release's full nupkg (by its
tag, with `gh release download`) into the output directory before `vpk pack` runs; `vpk pack` then finds
it there on its own and emits a delta package alongside the full one. `release.yml` picks the version
itself (`scripts/find-previous-release.mjs`): the newest published release that is older than the one
being released by SemVer precedence, release candidates included. A release that is not older (a newer
version that is somehow still published, or the same tag re-run) is never the base. The downloaded file
is kept in `packaging/windows/vendor/previous-release`, keyed on that version. If there is no older
release to diff against (the very first release, or a gap in the chain), only the full package is
produced — every install can always fall back to it. Local and PR builds omit `-PreviousReleaseRepoUrl` and never fetch anything or
produce a delta, so they stay offline and fast.

`vpk pack` also carries that downloaded previous-version nupkg forward into its own feed files
(`releases.win.json`, the legacy `RELEASES`), since it has no reason to know it should not. Right
after packing, `build-velopack.ps1` removes that package and rewrites both feed files to list only the
version being released (`scripts/prune-release-feed.mjs`); `release.yml` re-checks the result before
upload (`scripts/check-release-assets-single-version.mjs`) and fails the release if anything for another
version is still there. A client already on the previous version has that version's own full package
cached locally from when it installed or last updated, and needs only this release's delta; an older
client chains deltas across the feed entries of the releases in between instead.

If you build the Windows package locally and want the installer to include the Support section of **System › About**, set `VITE_SUPPORT_URL` before running `packaging/windows/build-velopack.ps1`:

```powershell
$env:VITE_SUPPORT_URL = "https://github.com/sponsors/jampat000"
powershell -ExecutionPolicy Bypass -File packaging/windows/build-velopack.ps1
```

After installing:

1. Launch `Weir` from the Start Menu or desktop shortcut.
2. Weir starts in the user session, not as a Windows service.
3. The .NET tray app (`Weir.exe`) launches the Weir server (`server\WeirServer.exe`) as a child process, watches it, and restarts it if it stops.
   Every deliberate stop (the LAN access toggle, Change port, Restart to update, Quit, and `--allow-lan` on a running Weir) asks the server to stop by setting its named event `Local\Weir-Stop-<server pid>` and waits up to 10 s for it to exit, so hosted services, running jobs and the database close in order. Only a server that does not exit in time, or cannot be asked, is killed. `tray-host.log` says which happened: `stopped cleanly in 0.3 s` or `did not stop in 10.0 s; killing it`. The event is per user and per Windows session; the server has no HTTP route that stops it.
4. The tray icon opens the local app in the browser and exposes the menu in [`tray-standard.md`](tray-standard.md): `Open Weir`, Pause or Resume processing, `Restart Weir`, `Copy address`, the LAN access items, `Change port`, the data and logs folders, `Start with Windows`, the update item, the version, `Report a problem...` and `Quit Weir`. The installer turns nothing on at sign-in by itself: the first run asks whether to start Weir with Windows, and Setup `--silent` never asks.
5. Application binaries install under `%LocalAppData%\Weir` (per-user, no admin required).
6. The local runtime root is created under `C:\ProgramData\Weir`.

Updates are handled by the .NET tray app via Velopack. Delta updates keep downloads small and rollback is automatic on failure. No separate updater service is needed.

Downloading an update never installs it, and the tray never leaves Velopack's installer waiting while Weir keeps running: that installer stops Weir and its server after about 60 s (#857). A downloaded update installs in exactly these cases, and each one stops the server cleanly first (the stop above, `stopped cleanly` in `tray-host.log`), so the installer only ever finds a tray that is about to end:

- **Quit** from the tray icon stops the server, then installs the update and does not start Weir again.
- **Restart to update** (the tray menu item, the balloon, or **Restart and apply** on System › About) stops the server, installs the update and starts Weir again without opening the browser.
- **Weir has been idle for 5 minutes**, in **Auto** mode only (#875). It is the same restart as **Restart to update**, started by the tray when nobody is there to press it, so a Weir left running for weeks still updates. See [Installing when idle](#installing-when-idle).
- **The next start.** When Windows ends the session or the tray is killed, so Quit never runs, the downloaded package stays on disk. The next tray start installs it before the port is chosen and before the server starts, silently, then Weir starts again on the new version. Each update is tried once this way (`update-start-attempt` in the data folder holds the version), so an install that fails cannot loop, and a person who chose **Notify only** never gets one. The log line `Update vX was left waiting to install. Installing it before the server starts.` marks it. This is the only install at start-up: the tray turns off Velopack's own start-up auto-apply (`SetAutoApplyOnStartup(false)`), which would otherwise install the package first and skip all of those checks (#865).

**Download only** downloads in the background and shows a notice you can click to restart and install. It installs when you do that, on **Restart and apply**, or on the next quit or start, and never by itself while Weir runs. **Notify only** downloads nothing by itself; **Download update** on System › About (or the tray menu's `Download update`) downloads in every mode, because pressing it is the person's choice. A `--silent` start shows no notice and installs the same ways.

### Installing when idle

Once an update is downloaded in **Auto** mode the tray waits for Weir to be idle: no file pass running, none being handed back, and none queued that could start, for 5 minutes in a row. Work starting during the wait starts the 5 minutes again. Queued work that cannot start, because its workflow is switched off, outside its schedule window or paused, does not count as busy; queued work whose schedule window is open does, and so does a pass that is running when its window closes. Scans and clean-up sweeps are not file work. Then the tray restarts Weir exactly as **Restart to update** does: a clean stop of the server, a silent install, and a start with `--no-browser` on the saved port.

`tray-host.log` follows it:

- `Update vX downloaded; installing once Weir has been idle for 5 minutes.`
- `Weir is idle. ...`, `Weir has work to do. ...` or `Weir has not said whether it is idle. ...`, each time the answer changes.
- `Weir has been idle for 5 minutes; installing update vX now.`
- `Update vX is waiting, but the update mode is now DownloadOnly, so Weir does not install it by itself.` The choice is read again just before installing, so switching away from **Auto** while an update waits stops the install.

How the tray learns Weir is idle: while `update-state.json` says an update is downloaded, the server rewrites `work-state.json` in the data folder every 15 seconds with `busy` and the time it looked (`checkedAt`). Nothing is written when no update is waiting, so a Docker install never writes it. The tray installs only on a fresh answer of idle; a missing, unreadable or over-a-minute-old file (the server stopped, restarting or stuck) counts as not idle and restarts the 5 minutes. It is a file and not an HTTP route on purpose: the tray has no signed-in session, an unauthenticated route would be reachable from other devices whenever LAN access is on, and the data folder is readable only by the account running Weir. What counts as file work is decided by the same rules the worker slots use to lease a job (`ProcessingJobStore.HasFileWorkAsync`), so "could start" and "would start" cannot differ.

How the tray learns what to show, and how it pauses Weir: two more files in the data folder, with the same reasoning as `work-state.json` (the tray has no signed-in session, and no route carries them).

- `tray-status.json` is written by the server whenever its contents change, at most once a second, whole to a scratch file and then renamed into place, so the tray never reads half of it. It is written when the server starts and a last time, with `server_ok` false, when it stops cleanly; a server that was killed leaves `server_ok` true. Keys are snake_case:

  ```json
  {"paused":false,"paused_until":null,"unreachable":{"managers":["Deluno on RIG"],"folders":["The watched folder for Movies"]},"server_ok":true}
  ```

  `paused_until` is an ISO 8601 UTC time for a timed pause and null otherwise. `unreachable` is what the tray's dot is amber for, in the words the tray shows: `managers` names the enabled media managers whose last connection test, by the heartbeat or the Test button, got no answer, and `folders` names the watched, work and output folders of the switched-on workflows that Weir cannot reach (missing, or not listable; a folder not set yet and a default work folder not made yet are not), as "The watched folder for Movies". Nothing about files or downloads is in the file. The first status waits (at most 5 seconds) for the first look at the folders, so the tray never hears "all well" before they have been looked at.
- `pause-request.json` is written by the tray: `{"paused": true, "requested_at": "<ISO 8601>"}`, or `false` to resume. The server applies it through `SuitePauseService` as "the tray": a pause lasts until it is resumed and leaves "keep looking for new files" as it stands. Activity records it like any other pause or resume, saying the tray did it, and the file is deleted once that has worked; if it has not, the request stays and is tried again every couple of seconds. Both keys are required. A request is answered once (the server remembers the last `requested_at` it applied), one made more than 2 minutes ago is dropped, so a file left while the server was down is answered when it starts only if it is fresh, and a file that is not that shape is ignored, noted in the log, and deleted. A file the tray rewrites while the server is answering is left in place and answered next.

- **System › About's update buttons.** The three buttons (**Check now**, **Download update**, **Restart and apply**) ask the tray for a step by creating an empty flag file in the data folder: `update-check-now`, `update-download-now` and `update-apply-now`, through `POST /api/v1/suite/check-update`, `/download-update` and `/apply-update` (administrators only, with the confirmation token). The tray hears them from a file watcher on the data folder (a burst of events is looked at once, after 150 ms; lost events or a watcher error build the watcher again and make it look again), deletes every flag it finds and acts on it once, so none is left for a later event. It looks once at start for a flag left before. A flag older than 5 minutes is thrown away unanswered, so a days-old download never runs in Notify-only mode. A step that cannot be taken (one is already under way, or the update is already downloaded, or a restart is asked for before the download finished) is answered by writing `update-state.json` as it truly is, so the page hears of it: the restart before the download says "Download the update first." `apply-update` is refused until an update is downloaded; `check-update` and `download-update` are refused once it is, and each is refused while the other is under way. The same step asked for twice is answered with the state it is already in. **The tray's heartbeat.** The tray rewrites `tray-heartbeat.json` (`{"at": "<ISO 8601>", "installed": true}`) at start and every 30 seconds; the server does not publish a change for it. A tray run from a copy that was not installed with the installer (a portable copy) writes the heartbeat too, with `"installed": false`, and does nothing else about updates: the server counts it as no tray for the buttons (`tray_running` is false), refuses the three requests with a plain sentence saying the copy cannot update itself and how to get a newer version, and says the same in the state's `cannot_update_reason`. The three endpoints answer 409 "The Weir tray isn't running, so Weir can't update itself from here." on a Docker or source install and when the heartbeat is older than 90 seconds, and `GET /api/v1/suite/update-state` says `tray_running` so the page turns its buttons off with that reason. A `checking` or `downloading` in `update-state.json` that a tray that has gone quiet left behind reads as `idle`, and a flag older than 2 minutes, or one with no tray beating, does not read as a step under way. A download asked for before the tray has found an update finds it first, and says "There is no newer version of Weir to download." when there is none.
- `update-state.json` is written by the tray, whole and renamed into place, at every step: `{"state":"idle|checking|downloading|downloaded|failed","downloaded":false,"version":"1.2.3"|null,"failure":"<plain reason>"|null,"checkedAt":"<ISO 8601>"}`. `checkedAt` is when the last look at GitHub that got an answer was made, whether or not it found anything newer; it is left out until the tray has looked since it started. `idle` with a `version` is an update the tray found and has not downloaded; `failed` carries the reason in plain words (it could not reach GitHub, could not save the update). `downloaded` stays beside `state` for the readers that only ask whether an update waits. `GET /api/v1/suite/update-state` answers it with `pending_version` for `version` and `last_checked_at` for `checkedAt`, and reads `checking` or `downloading` from the moment a person asks, before the tray has taken the flag, so the click shows at once. The server publishes `update` when the file is written, and System › About follows it with no timer. While update checking is off, a check a person asks for still happens, and About shows its answer from `pending_version` and `last_checked_at` beside the line saying Weir will not look again by itself.

If an operator runs a manually staged copy without Velopack install metadata, the
tray keeps `Check for updates` visible and sends it to the browser-based release check
on **System › About**. It must not silently remove the update action.

This design is intentional. Running in the user session avoids common NAS or external-drive access issues that affect Windows services, while keeping writable configuration, logs, backups, and the SQLite database out of the application install directory.

### Installing Weir from another program

`Weir-win-Setup.exe` run plain assumes a person is at the interactive desktop, both for its own
install UI and for the app launch it does afterward. A program driving Weir unattended (another
installer, a provisioning script) must pass `--silent` instead, or Setup can hang indefinitely with
no window and no exit code to check (#779):

```
Weir-win-Setup.exe --silent
```

Exits 0 on success, non-zero on failure, within seconds — `--silent` also skips Velopack's
post-install app launch, so nothing here waits on Weir itself. After a first install, start Weir explicitly, and
watch for it becoming ready rather than for the process to exit — it is a foreground app that keeps
running once started, exactly like a person's own copy:

```
"%LocalAppData%\Weir\current\Weir.exe" --port 9400 --silent
```

`--silent` on `Weir.exe` guarantees no UI at all — no port dialog, no error message box, no browser
tab — regardless of whether the session looks interactive. Poll `GET http://127.0.0.1:9400/ready`
until it answers `{"ready": true}` (a healthy start typically takes a few seconds; 60 seconds is a
generous timeout for a start that goes well; a start that has to be retried takes longer, see below). An early exit means the tray gave up, after retrying;
its exit code is non-zero and
`tray-host.log` under the runtime home (`C:\ProgramData\Weir` by default) says why. When the server never answered, `tray-host.log` also describes the stuck process (its processor time, threads and the files it had loaded), and `server-host.log` beside it holds everything the server printed or wrote to its error output, each line marked with the process id. The server's own `logs\weir.log` says `Weir ... is starting` before anything that can block, then `Opening the database`. The tray supervises every start (the first, one after a crash, Restart Weir), and a start is hung when it stops reporting progress, not after a fixed time. A caller that starts Weir and polls `/ready` should therefore allow about three minutes for a Weir that has to retry (five hung starts take about three minutes), and longer for a very large database, which says how long it needs. How it decides, what it logs and where its numbers come from is in [`start-supervision.md`](start-supervision.md).

**Over a running Weir (#942).** Setup stops the running Weir, tray and server, before it runs any hook, and starts the new Weir itself only when it is not silent. So a silent Setup over a running Weir would leave it stopped. To prevent that, a Setup `--silent` over a Weir that was running starts Weir again, and one over a Weir that was not running leaves it stopped:

- **Knowing it was running.** The tray sets a mark, the volatile registry key `HKCU\SOFTWARE\WeirTrayRunning`, when it starts, and clears it when it exits in order (Quit, an update, the end of the Windows session). The mark records the tray's process id, its start time and the `Weir.exe` it runs from. Setup ends the tray without clearing it, so the new version's after-install hook counts Weir as running only when the mark names the `Weir.exe` of the install being upgraded (`<install>\current\Weir.exe`, compared without regard to case) and that process is no longer running. A tray run from anywhere else (a portable copy, the package folder, a development build) never counts, so a first install starts nothing. Uninstalling clears the mark. A restart or a sign-out removes the key, so a Weir that was off before the PC restarted is never mistaken for a running one. A tray that crashed also leaves the mark, so a silent Setup after a crash starts Weir.
- **Starting it.** The hook cannot start the tray itself, because Setup stops everything running from the install folder again as soon as the hook ends. It starts a PowerShell from System32 instead, through the shell so that it inherits none of Setup's handles: a caller capturing Setup's output sees it reach end-of-file as soon as Setup exits, while Weir keeps running. That PowerShell waits for Setup to exit and then starts `Weir.exe --no-browser --after-setup`: the saved port and data folder, no browser and no balloon, as at sign-in.
- **A plain Setup keeps Velopack's own start.** Velopack has already started Weir by the time Setup exits, and a start carrying `--after-setup` does nothing when a tray from this install is running.

`tray-host.log` says which happened: `Weir was running before this install. It starts again once Setup ...`, `Weir was not running from this install before Setup, so it is left stopped.` or `Start after Setup: Weir is already running, so this start has nothing to do.` A caller that starts Weir itself after Setup, as above, stays right: that second start does nothing.

**Don't wait on the process tree.** Weir keeps running after Setup exits — that is correct, not a
hang — so a caller must wait for Setup's own exit (or, for the second command above, for `/ready` or
`/health` to answer), never for "the output stream closed" or "every process this started has
exited" as its signal. If a caller redirects a launched process's stdout/stderr through pipes (the
ordinary way to capture output — `Process.StandardOutput`/`StandardError` in .NET,
`subprocess.communicate()` in Python, and similar in most languages), Windows only signals
end-of-file on those pipes once every process holding a duplicate of the write end has closed it,
including whatever that process went on to start. Weir.exe closes any stdio handles it inherited
before it does anything else, specifically so it is never the process still holding a caller's pipe
open (`apps/tray/Weir.Tray/InheritedStdioHandles.cs`); `scripts/smoke-windows-package.ps1` proves
this against the real `Weir-win-Setup.exe` and the real installed `Weir.exe`, both piped the way a
capturing caller would.

A silent install never shows the one-time Windows admin (UAC) prompt Weir otherwise asks to create its firewall
rule for LAN access, and without `--allow-lan` Weir is local-only: the server listens on `127.0.0.1` and `[::1]`
and nothing else, so no other device on the network can connect. A program that needs LAN access runs the
installed `Weir.exe --allow-lan`: it always turns LAN access on (a Weir that is already running restarts within a
few seconds to listen for the network), with no prompt of any kind. From a process that is already elevated it
also creates the firewall rule; it never tries to elevate itself. An unelevated caller still gets LAN access
turned on and a zero exit code, plus a log line saying the rule was not created, so Windows Firewall decides
whether other devices get through. Full detail:
[Windows Installer → Firewall and LAN access](https://github.com/EJM-Digital/Weir/blob/main/docs-site/docs/deployment/windows.md#firewall-and-lan-access).

Full detail, including `WEIR_PORT` as an alternative to `--port`: [Windows Installer → Installing
Weir from another program](https://github.com/EJM-Digital/Weir/blob/main/docs-site/docs/deployment/windows.md).

## Docker

Docker images, pre-releases included, are published from the same tag workflow.

If Docker Desktop is broken or not installed locally, do not block the release
on this workstation. Run the remote validation workflow instead:

```powershell
.\scripts\verify-docker-remote.ps1
```

That command triggers the `CI` workflow for the current ref and watches it.
The Docker image build and Docker smoke test run on GitHub infrastructure.

Pull and run:

```bash
docker pull ghcr.io/ejm-digital/weir:1.0.0-rc.1
docker run --rm \
  -p 9347:9347 \
  -v weir-data:/data/weir \
  ghcr.io/ejm-digital/weir:1.0.0-rc.1
```

Or use the root `compose.yaml`:

```bash
docker compose pull
docker compose up -d
```

No env file is required for the default all-in-one container path. Create `.env.weir`
only if you want to override defaults such as the image tag or runtime home.

## Not shipped

- Windows service mode
- Windows installer code signing
- NuGet publishing
- npm publishing
- automatic version bumps or release bots

## Related files

- `.github/workflows/ci.yml`
- `.github/workflows/release.yml`
- `docs/release-governance.md`
- `docs/smoke-checklists.md`
- `docker/README.md`
- `docs/local-development.md`
