# Plan: the first build of the reviews module

- **Status:** Draft, 2026-12-14
- **Design:** [PRD](../prd/reviews.md) and [ERD](../erd/reviews.md) of the `reviews` module. Requirement ids (R3, X7 and so on) refer to them.

The first build makes the whole module work with the **fake reviewer** (PRD section 3): targets, the start rules, runs, the worker, outcomes, findings and the screens, tested end to end without an LLM and without cloning. Cloning, the change, the prompt and the LLM reviewer come in the next build; nothing in this one has to change for them.

## Decisions (2026-12-14)

1. **The `sources` Contracts come from nuget.org.** Branchyard publishes `Branchyard.Sources.Contracts` before this module uses it (step 1), and this repository depends on the published package only, never on Branchyard's source.
2. **The add-on's own screens first.** This build ships the module's own screens (targets, the review page with **Copy concerns** and **another round**, the runs of a pull request). The review column in Branchyard's Pull requests list needs an extension slot in Branchyard's web, which is a later change of Branchyard.

## Steps

Each step is one pull request (two where marked), with its own tests, merged before the next starts.

| # | Where | What | Done when |
|---|---|---|---|
| 1 | `eolent-branchyard` | **Release of the Contracts package.** A `release.yml` like the Eolent add-ons': on a tag `sources-contracts-v<version>` it packs `Branchyard.Sources.Contracts`, checks the package (metadata, readme, licence, symbols, no dependency), writes the SBOM, attests the origin, and publishes to nuget.org only when the variable `PUBLISH_ENABLED` is `true` and a maintainer approves the `release` environment, with trusted publishing (no long-lived key). `docs/releasing.md` says how. The version moves to `0.1.0-alpha.3`, because the target branch and draft flag changed the positional record (no earlier version was ever published, so nobody has to migrate) | The workflow packs and checks on a tag; after the one-time setup below, `0.1.0-alpha.3` is on nuget.org |
| 2 | here | **Skeleton.** A module repository like the Eolent add-ons: `Branchyard.Reviews.slnx`, central package versions (the Eolent version Branchyard builds against, and the Contracts package of step 1), the five layer projects of the module from the `eolent-module` template (`--prefix Branchyard --external true`), the manifest, a test project with the kernel's test host and a fake of the `sources` Contracts, architecture and manifest tests, and CI (format, build, test, data tests on PostgreSQL, the Contracts package restored from nuget.org). **It starts only after step 1 has published**, which needs the one-time setup below | CI green on an empty module that the test host starts |
| 3 | here | **Domain and policy.** `ReviewTarget`, `ReviewRun`, `Finding`, `ReviewOutcome` with their state changes; the chain of start rules (R3) with `IReviewStartRule` in the Contracts; the outcome precedence (OC1, OC2); all as pure functions with **table tests**, one row per case, including a run being stopped (rule 6) and a draft that becomes ready (rule 5) | The table tests of R3, R5, R6 and OC2 pass |
| 4 | here (two PRs) | **Data and API.** The model of the ERD (indexes, the partial unique index on runs in progress, the constraints), stores, and the operations: targets (T1–T4), runs (list, get, ask for another round, cancel; R2, R7), findings (list with filters, resolve; F1–F3), with `If-Match` and `Idempotency-Key` (C1); the handlers of `sources.pull-request.*` (R1, R5, R6); the permissions and events of PRD sections 6 and 7 (the two jobs, `Reviews.Jobs.Run` and the three settings, run timeout, most findings and waiting time, come with step 5, whose worker and reaper they drive); the Contracts lookups of K1 and K2 and `IReviewResultSink`, called only by the API's handler of `reviews.run.completed` with the stored run (E1, E2) | The data tests on PostgreSQL pass, including two requests for one pull request racing (R4) |
| 5 | here | **Worker and the fake reviewer.** A worker process (its own project) that claims with `FOR UPDATE SKIP LOCKED`, renews its heartbeat, reads `stopRequested`, asks the fake reviewer and hands its result to the API's internal endpoint, which checks it (X6) and ends the run in one transaction (X7); the endpoint authenticates the worker process with its credential (X4); the dispatch job and the reaper with the one repeat (X2); the settings `Reviews.RunTimeoutMinutes`, `Reviews.MaxFindings` and `Reviews.WaitForChecksMinutes` | An end-to-end test: an event starts a run, the worker completes it, the outcome and the event are written, a sink is called from the API; a stalled run is failed and repeated once |
| 6 | here | **Screens.** A React module on the Eolent kit in `web/`: targets, the runs of a pull request, the review page with filters, resolve, **Copy concerns** and **Copy one** in the format of F4, and **another round**; texts in English and Czech; tests of the copy text (one per optional line) | The screens' tests pass against the generated client |

## One-time setup before step 1 publishes (the maintainer, on the websites)

1. nuget.org, Trusted Publishing: a policy for the account that will own `Branchyard.Sources.Contracts`, with the repository `eolent/eolent-branchyard`, the workflow `release.yml` and the environment `release`. Optionally reserve the `Branchyard.` prefix.
2. GitHub, settings of `eolent-branchyard`: the environment `release` with the maintainer as required reviewer; the variables `NUGET_USER` and `PUBLISH_ENABLED` (`true`).

## Not in this build

- Cloning, the change against the target branch, `.reviewbot.yaml`, the prompt and the LLM reviewer (X3, X5, S1, S2), and the clone credential handed to the worker (X4's first half).
- The review column in Branchyard's Pull requests list, and composing this module into Branchyard's host and web (Branchyard's host builder and web slot).
- Waiting for checks (W1, W2, W3): `sources` does not offer the build status (PRD section 9, N3), so runs are queued at once, no run is skipped for failed checks and the job that moves waiting runs has nothing to do; the screen says so.

The plan adds no requirement: it orders the PRD and ERD into pull requests, and what it leaves out is listed here.
