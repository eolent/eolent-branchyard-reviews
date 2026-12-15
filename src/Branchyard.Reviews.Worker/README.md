# The review worker

A process of its own that does the reviews of the `reviews` module (PRD section 4.4, ERD section 5). It runs beside the Branchyard host, against the same PostgreSQL database.

## What it does

1. **Claims** the oldest queued run of any tenant with `FOR UPDATE SKIP LOCKED` (X1): two workers never take the same run, and none waits for another's lock. The run becomes `running`, with this process's instance id as `claimedBy`.
2. **Renews the heartbeat** every minute while it works. The heartbeat also reads `stopRequested`: a run told to stop (a newer head, a closed pull request, a person's cancel) is stopped and the worker tells the API; a run that is no longer its own (the reaper failed it as `stalled`) is dropped.
3. **Asks the reviewer.** This build has the fake reviewer only (`FakeReviewer`): it reads no code, calls no model and answers one warning. The LLM reviewer and the clone (X3, X5) come later; their prompts are already here (`Prompts/find.md`, `Prompts/check.md`, put together by `ReviewPrompt`, see [the prompt plan](../../docs/plans/review-prompt.md)). So is the LLM reviewer's model side, not yet used by the worker: `ClaudeReviewer` (both passes on Claude Sonnet 5.5 through the Anthropic Messages API) and `RepositoryTools` (the read-only `read_file`, `grep` and `list_files` over a checked-out repository); the evaluation runs them today ([eval/README.md](../../eval/README.md)).
4. **Hands the result to the API** (`POST /internal/reviews/runs/{id}/result`, `/failure` or `/stopped`). The API checks the answer (X6), stores the findings, ends the run, updates the outcome of its head and publishes `reviews.run.completed`, all in one transaction (X7). The worker writes no end of a run itself.

In the database it only claims and renews. It references no project of the module, holds no key ring and calls no result sink. A failed heartbeat is tried again at the next tick, and a report that meets a server error or no answer is sent again up to three times. If the API refuses the credential (401) or has none configured (404), the worker stops instead of claiming more runs; it refuses to start with a key shorter than 32 characters. A run it still leaves behind (a crash, a lost connection) is failed as `stalled` by the API's reaper after the run timeout and asked again once (X2).

## Settings (environment)

| Variable | What |
|---|---|
| `REVIEWS_WORKER_DATABASE` | The connection string of the application's PostgreSQL database. |
| `REVIEWS_WORKER_API` | The API's internal address, for example `http://host:8080/` (a missing trailing slash is added, so a path prefix is kept). Do not route `/internal` through the public proxy. |
| `REVIEWS_WORKER_KEY` | The worker process's credential, at least 32 characters. The API must have the same value as `Reviews:Worker:Key` (environment `Reviews__Worker__Key`). Without it the API answers 404 on `/internal/reviews`. |
| `REVIEWS_WORKER_FAKE_REVIEWER` | Must be `true`: this build has only the fake reviewer, which writes one made-up finding on every head, so the process refuses to start unless a deployment opts in (tests and demos). |

The credential authenticates the process, not a run: the API takes a report only for a run that is `running` and claimed by the instance id the report names, and a report for any other run changes nothing (409).

```bash
REVIEWS_WORKER_DATABASE="Host=...;Database=...;Username=...;Password=..." \
REVIEWS_WORKER_API=http://localhost:5000/ \
REVIEWS_WORKER_KEY=... \
REVIEWS_WORKER_FAKE_REVIEWER=true \
dotnet run --project src/Branchyard.Reviews.Worker
```

## The API side

- `WorkerEndpoints` (Api): the internal endpoint. It is not an operation of the module and not in the API description. The host maps it with `app.MapEolentReviewsWorker()`.
- `RunHandoff` (Application): takes a result, a failure or a stop. `FindingChecks` holds the checks of X6. The checks that need the change, such as a file the change does not touch, come with the clone.
- `Reaper` and the jobs `Reviews.ReapStalled` (every 5 minutes) and `Reviews.Dispatch` (every minute), in each tenant; the permission is `Reviews.Jobs.Run`. The host needs the jobs module (`AddEolentJobs`, `MapEolentJobs`).
- Settings: `Reviews.RunTimeoutMinutes` (15), `Reviews.MaxFindings` (50), `Reviews.WaitForChecksMinutes` (30, no effect until `sources` offers a build status).

The tests are `WorkerTests` (end to end on PostgreSQL) and `FindingChecksTests`.
