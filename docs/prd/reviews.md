# PRD: Reviews

- **Module:** `reviews`, an add-on to [Branchyard](https://github.com/eolent/eolent-branchyard)
- **Status:** Draft
- **ERD:** [Reviews](../erd/reviews.md)
- **Date:** 2026-12-14
- **Depends on:** Branchyard's `sources` module, through its published Contracts package (`Branchyard.Sources.Contracts`) and its events only (see section 9 for what this module needs from it that it does not offer yet)
- **Used by:** people in Branchyard's web application; other add-ons through the extension points of section 4.8

## 1. Purpose

A team that follows its open pull requests in Branchyard also wants a first review of each change before a person reads it: an LLM reads the change at its head commit and writes down concerns, each with a file, lines, a severity and a suggested fix. `reviews` runs those reviews for the repositories an administrator enables, keeps every run and its concerns, and shows them in Branchyard: a column in the pull request list, a review page, a button that copies the concerns as plain text (to paste into a coding agent or a reply), and a button that asks for another round.

**This module only reads.** It reads pull requests through `sources`, clones the repository at the reviewed commit and keeps the result in Branchyard's database. It **never writes to the code host**: no comment, no status, no check, no reaction. Writing a review to a code host, limiting how many automatic reviews a pull request gets, and the further filters that make reviews quieter are for other add-ons, which plug in through the extension points of section 4.8 and never reach into this module's tables.

## 2. Users

| Who | What they do |
|---|---|
| Administrator | Enables review for a project of `sources` and sets its options; sets the LLM endpoint, its key and the default model |
| Tester, developer | Read the reviews of a pull request, copy the concerns, mark a concern resolved, ask for another round |
| Viewer | Reads reviews |
| The review worker | A process of the same application (same image, another entry point) that claims queued runs, clones and asks the reviewer; acts as the system |
| The jobs | Move waiting runs on, and fail runs whose worker stopped answering; act as the system |
| Another add-on | Adds rules that decide whether a run starts, and receives each finished run (4.8) |

## 3. Concepts

- **Review target.** A project of `sources` that is reviewed, with its options. A project that is not a target is never reviewed. Targets are **opt-in**: nothing is reviewed until an administrator enables it.
- **Review run.** One attempt to review one head commit of one pull request. It has a **trigger** (`automatic`: a new pull request or a new head; `manual`: a person asked) and a **trigger source** (`event`: a `sources` event; `ui`: a person in Branchyard; `extension`: another add-on, for example a mention on the code host that the add-on reads). A run moves through the states of section 5 and ends in exactly one terminal state.
- **Finding.** One concern of a completed run: a file and lines, a severity (`critical`, `warning`, `info`, `nitpick`), a confidence, a type and a category, a title, the comment, the evidence, what a person should verify, and a suggested fix.
- **Outcome.** The result shown for one head commit of a pull request: `clean`, `findings`, `skipped`, `failed` or `superseded`, with the number of findings per severity.
- **Reviewer.** The code that turns a clone, a diff and a prompt into findings, behind one interface. The first build ships a **fake reviewer** that returns recorded findings, so the whole module (policy, worker, screens, extension points) is built and tested before an LLM is involved. The LLM reviewer replaces it without changing anything else in the module.
- **Start rule.** One check in the chain that decides whether a run may start (4.2). The module has its own rules; other add-ons add theirs.
- **Result sink.** Code of another add-on that is told about each run that reached a terminal state (4.8).

## 4. Requirements

### 4.1 Targets

- **T1.** An administrator can make a project of `sources` a review target. A project is a target at most once. The project is referenced by its id only (no foreign key to another module) and looked up through the `sources` Contracts; a project that `sources` does not know is refused.
- **T2.** A target has these options: **enabled** (on when created unless the request says otherwise), **automatic reviews** (on), **review pull requests from forks automatically** (**off**), **wait for checks** (on; see W1), a pattern of **check names to ignore** while waiting, and the **model** (empty: the installation's default model).
- **T3.** A target can be disabled and enabled again. A disabled target starts no run; its runs, findings and outcomes stay readable. A project that `sources` reports as deactivated is treated as a disabled target until it is active again, and the target's page says why.
- **T4.** A target is never deleted while it has runs; it is disabled instead.

### 4.2 Starting a run

- **R1.** When `sources` reports a new pull request, or a new head commit of an open one (`sources.pull-request.created` and `sources.pull-request.updated`, which carry the head commit), of a project that is an enabled target with automatic reviews on, the module asks for an **automatic** run of that head. An event whose head **already has a run, in any state**, is ignored before the chain of R3 runs: it writes no run and no event. The one exception is a draft that became ready (R3 rule 5). So an update that did not move the head (a new title, a changed target branch) leaves no trace, and a head that failed or was skipped is asked again only by a person (R2) or by the one repeat of X2. The same holds for a pull request that is **reopened** with the head it had when it was closed: its runs were `cancelled` (R6), so it gets no automatic review and a person asks another round; a reopened pull request with a new head is reviewed as any new head. `cancelled` stays a state that blocks rule 3, like `completed`, so a head is never reviewed automatically twice.
- **R2.** A person with the right can ask for a **manual** run of the current head of an open pull request of an enabled target ("another round"), from the pull request list or the review page.
- **R3.** Whether a run may start is decided by a **chain of start rules**; every rule must allow it, and the first that refuses gives the reason. That reason is stored on a `skipped` run (automatic) or returned to the person (manual, with a stable error code); the exception is rule 3, whose refusal is never stored. The module's own rules, in this order:
  1. the target is enabled and its project active (T3);
  2. the pull request is open, and the head asked for is its current head (the reaper's repeat of X2 may name an older one);
  3. **same head:** an automatic run is refused when the head already has a run that is not `skipped`, `failed` or `superseded` (a manual run on the same head is allowed: that is what "another round" means). Events never reach this rule (R1 ignores them first), except a draft that became ready (rule 5), whose head has only `skipped` runs, which this rule allows; it guards automatic requests of other add-ons, and its refusal is **not stored**, because the head already shows its run;
  4. **forks:** an automatic run of a pull request from a fork is refused unless the target allows it (T2); a manual run is allowed;
  5. **drafts:** an automatic run of a draft pull request is refused, when `sources` reports drafts (its R9: true, false or unknown; unknown counts as not a draft). When a draft becomes ready (`sources.pull-request.updated` with the draft flag now false) and every run its head has is `skipped` with the reason `draft` (one or more), the module asks for an automatic run of that head: this is the one event R1 does not ignore for a head that already has a run;
  6. **one at a time:** a manual run is refused while **the same head** has a run that is `waitingForChecks`, `queued` or `running` and **not being stopped**. A run of an older head never blocks a request for a newer one, manual or automatic: it is superseded first (R5) (a run told to stop by R5, R6 or R7 no longer counts, see section 4 of the [ERD](../erd/reviews.md)).

  Other add-ons append their rules (4.8). **Without another add-on there is no limit on automatic reviews**: every new head of an enabled target is reviewed once, and a burst of pushes costs one review, because a newer head supersedes a waiting one (R5).
- **R4.** The decision and the new run are saved together, and two decisions for the same pull request at the same moment cannot both start a run: the database refuses a second run in progress (`waitingForChecks`, `queued` or `running`, not being stopped) for one pull request (see the [ERD](../erd/reviews.md)), and the loser decides again with what the winner wrote.
- **R5.** **A newer head supersedes.** When a run is asked for a new head, the runs of older heads of the same pull request that are `waitingForChecks` or `queued` become `superseded`; one that is `running` is told to stop and becomes `superseded` when its worker notices (at its next heartbeat at the latest), and its partial result is not kept. A manual run on the same head never supersedes a running one (rule 6 refuses it instead).
- **R6.** When `sources` reports a pull request closed (`sources.pull-request.closed`), its runs that are `waitingForChecks` or `queued` become `cancelled` with the reason `pullRequestClosed`, and a running one is told to stop as in R5.
- **R7.** A person with the right can cancel a run that is `waitingForChecks`, `queued` or `running`.

### 4.3 Waiting for checks

- **W1.** When the target waits for checks and `sources` offers the build status of the head (section 9), a new run is `waitingForChecks` until every check of the head, apart from the ignored ones, has finished, or until **30 minutes** (a setting) have passed; then it is `queued`. Without a build status from `sources` the option has no effect and the screen says so; runs are `queued` at once.
- **W2.** When a check of the head failed, an **automatic** run is `skipped` with the reason `checksFailed`; a **manual** run is reviewed anyway.
- **W3.** A job moves waiting runs on every minute (W1); it reads the build status through `sources` and never asks the code host itself.

### 4.4 Running a review

- **X1.** The review worker claims the oldest `queued` run; two workers never claim the same run. A claimed run is `running`, carries the worker's instance id and a **heartbeat** that the worker renews while it works.
- **X2.** A run whose heartbeat is older than the **run timeout** (15 minutes, a setting) is `failed` with the reason `stalled` by the **reaper**, a job of the API process every five minutes. The reasons `stalled`, `endpointUnreachable` and `rateLimited` may pass; every other reason of a failure is final (the reason codes are listed in the [ERD](../erd/reviews.md)). A run that failed for a reason that may pass is asked again **once**, and **only the reaper does it**, whoever failed the run: at its next pass it asks for a run of the same head with the next attempt number, through the same transaction and the same chain of start rules as any request (section 4 of the ERD), so a disabled target, a closed pull request or a head that is no longer current gets no repeat. When a run is already in progress for the pull request (a person asked meanwhile), no repeat is made. Otherwise the run stays `failed` and a person can ask another round.
- **X3.** The worker clones the repository at the head commit with a **read-only** credential, computes the change against the target branch, and gives the reviewer the clone, the change, the target's model and the prompt. The clone is removed when the run ends, and the worker removes clones left by an earlier process when it starts. **Code in the clone is read, never run**: the worker runs no build, no test, no hook and no script of the repository, and the reviewer's tools only read files and search text.
- **X4.** The worker holds **no key that can decrypt a stored secret**. For each claimed run it asks the application's API, on an internal endpoint that only the worker can reach, for that run's clone credential and the LLM key; it keeps them in memory for the run only, and never writes them to the database, a log, a file in the clone, a finding or an event. A credential that can write to the code host is never given to the worker (section 9). The worker sends its result back over the same internal endpoint (X7); in the database it only claims runs and renews its heartbeat (X1). The endpoint **authenticates the worker process** with a credential that the installation gives that process (an environment secret, never stored in the database); the run's `claimedBy` only says which worker may answer for the run and is not a credential, because anyone who can read the table can read it.
- **X5.** The prompt is the module's own prompt plus, when the repository has one, the instructions of a **`.reviewbot.yaml`** file read **from the target branch, not from the pull request's head**, so a change cannot rewrite the instructions it is reviewed with. The module reads `prePrReviewPrompt`, `postPrReviewPrompt` and `customSuggestions`; other keys (for example `standardsRepos`, `databaseRepos`) are left to other add-ons and ignored without them; a file that cannot be read is noted on the run and the review goes on without it.
- **X6.** The reviewer's answer is checked before it is stored: a finding without a file, a title or a comment, with a severity outside the set, with lines outside the file or with a file the change does not touch is **dropped**, and the run records how many were dropped. At most **50 findings** (a setting) are stored per run, the most severe first; the run records separately how many were left out over that limit, and the review page says the list was cut. A finding whose confidence is outside 0 to 1 or below the **confidence cut-off** (80 %, a setting) is dropped too; a finding without a confidence is not held to it. A finding of type `promptInjection` (text in the change that tries to instruct the reviewer) keeps only its location and gets fixed texts, so nothing of the reviewer's or the change's wording is copied into a coding agent. An answer that cannot be read at all fails the run (`invalidAnswer`); an answer whose findings were all dropped completes the run with no finding kept and says how many were dropped.
- **X7.** The worker hands its result (or its failure and reason) to the **API process**, which checks it (X6) and writes the run's terminal state, its findings, the outcome of its head and the event `reviews.run.completed` in **one transaction**, so no other module or add-on hears of a run whose result was not saved. The API accepts a result only for a run that is `running` and claimed by the worker that sends it. The worker never writes a terminal state, a finding, an outcome or an event.
- **X8.** A run records the model, the input and output tokens, the version of the reviewer's prompt and, when the endpoint reports it, the cost.

### 4.5 Outcomes

- **OC1.** Each head commit of a pull request that had a run has one outcome. A completed run sets it to `clean` (no finding kept) or `findings`, with the counts per severity; the latest completed run of the head wins, so another round can lower the counts.
- **OC2.** **A weaker outcome never replaces a stronger one**: an outcome from a completed run is never replaced by `failed`, `skipped` or `superseded`, and among those three `failed` is stronger than `skipped`, which is stronger than `superseded`. A `cancelled` run does not change the outcome.
- **OC3.** The pull request list shows the outcome of the pull request's **current** head, or that a run is waiting, queued or running; a pull request whose last outcome belongs to an older head says so ("reviewed at an older commit").

### 4.6 Findings and the review page

- **F1.** The review page of a pull request shows the latest run of the current head (its summary, outcome, model, time taken and findings) and lists the older runs, each readable.
- **F2.** Findings can be filtered: all or unresolved only, and by severity. They are ordered by severity, then file and line.
- **F3.** A person with the right can mark a finding **resolved** and not resolved again. Resolution belongs to that finding of that run; a later run's findings start unresolved (whether a resolution can follow a finding to the next run is an open question, section 10).
- **F4.** **Copy concerns** puts the findings shown (after the filters) on the clipboard as numbered plain text, the same for every finding:

  ```
  1. [critical] <title>
     <file>:<start line>-<end line> · <type> · <category> · confidence <0.00-1.00>
     <comment>
     Evidence: <evidence>
     Verify: <what to verify>
     Suggested fix:
     <suggested fix>
  ```

  A line whose value is empty is left out. The location is `<file>:<start line>-<end line>` for a range, `<file>:<line>` when both lines are the same, and `<file>` alone for a finding about the whole file. Confidence is written with two decimals and left out when the reviewer gave none, as are `type` and `category`. **Copy one** does the same for one finding, numbered 1. The text is built in the browser from what the page already shows; no operation of the API is added for it.
- **F5.** A finding's text can contain code of the repository. It is shown to people who may read reviews and is never put in an event, an audit entry or a log line.

### 4.7 Secrets and settings

- **S1.** The LLM key is a **secret setting** of the installation: written by an administrator, never returned by any operation, never logged. The endpoint's address, the default model, and the limits named in this PRD (30 minutes for checks, 15 minutes for a run, 50 findings, the 80 % confidence cut-off) are ordinary settings.
- **S2.** The LLM endpoint is called through the platform's client for outside services (time limits, limited repeats of reads only, a circuit that opens, no redirects) with the platform's address check, so the endpoint must be a public address or one on a network the operator listed for that client.

### 4.8 Extension points

- **E1.** The module's Contracts offer, for other add-ons: **start rules** (`IReviewStartRule`: given the pull request, the head, the trigger and the runs the head and the pull request already have, allow or refuse with a stable code; appended after the module's own rules, R3), and **result sinks** (`IReviewResultSink`: given a run that reached a terminal state, with its outcome and its findings).
- **E2.** A result sink is called in **one place**: the module's own handler of `reviews.run.completed`, in the API process, once per run and sink. It is **never** called by the worker, so code that writes to a code host never runs where the reviewed code is. A sink that fails is retried by the platform's handling of events; a sink never changes the run. The handler gives a sink the run, outcome and findings **as stored**, read by the run id of the event, never the event's own content. A finding's text is the output of an LLM that read untrusted code: a sink treats it as **untrusted text** (it escapes it, it never follows it as an instruction, and it never puts it anywhere that runs it).
- **E3.** A run asked for by another add-on (trigger source `extension`) goes through the same chain of start rules as any other.
- **E4.** No extension point gives access to a stored secret, to this module's tables or to the worker. The points that change how the reviewer works (prompt blocks, more filters of findings, more tools for the reviewer) come with the LLM reviewer, as additions to the Contracts.

### 4.9 Contract offered to other modules and add-ons

- **K1.** The Contracts offer runs and outcomes **by id**, **by pull request** (the runs and the outcome of its current head) and **by many pull request ids** (for a list), with the counts per severity, and the findings of one run.
- **K2.** Every result carries ids of `sources` (pull request, project), never a copy of their names.

### 4.10 Concurrency and repeats

- **C1.** A change to a target and the resolution of a finding need the record's version (`If-Match`); a stale version is refused. Making a project a target and asking for a manual run can be repeated safely with the same `Idempotency-Key`, as in Eolent's [API conventions](https://github.com/eolent/eolent/blob/main/spec/api-conventions.md).

## 5. Lifecycles

| Entity | States | Transitions |
|---|---|---|
| Target | enabled, disabled | either way (T3) |
| Run | `waitingForChecks`, `queued`, `running`, and the terminal `completed`, `skipped`, `failed`, `superseded`, `cancelled` | new → `waitingForChecks` (W1) or `queued`, or straight to `skipped` when a start rule refuses an automatic run (R3); `waitingForChecks` → `queued` (W1) or `skipped` (W2); `queued` → `running` (X1); `running` → `completed` or `failed` (X2); `waitingForChecks`, `queued` or `running` → `superseded` (R5) or `cancelled` (R6, R7). A terminal state is never left; asking again makes a new run (X2) |
| Finding | unresolved, resolved | either way (F3) |
| Outcome | `clean`, `findings`, `failed`, `skipped`, `superseded` | by the rules of OC1 and OC2 |

## 6. Permissions

| Permission | Allows |
|---|---|
| `Reviews.Targets.Read` / `Manage` | read targets; make a project a target, change its options, disable and enable it |
| `Reviews.Runs.Read` | the pull request column, the review page, runs and outcomes |
| `Reviews.Runs.Request` | another round (R2) |
| `Reviews.Runs.Cancel` | R7 |
| `Reviews.Findings.Read` | the findings of a run, and copying them |
| `Reviews.Findings.Resolve` | F3 |
| `Reviews.Jobs.Run` | start the module's jobs by hand |

Branchyard's roles: the **viewer** gets the three `Read` permissions of runs, findings and targets; the **tester** gets those, `Runs.Request` and `Findings.Resolve`; the **administrator** gets all. Reading a review needs `Sources.PullRequests.Read` too, because the screens show the pull request.

## 7. Events and jobs

Events: `reviews.target.created`, `.updated`, `.disabled`, `.enabled`; `reviews.run.completed`, published for **every** terminal state (completed, skipped, failed, superseded, cancelled), with the run's id, the pull request's and the project's ids, the head commit, the terminal state, the reason code and the counts per severity; `reviews.outcome.changed`, with the pull request's id, the head commit, the outcome and the counts. **No event carries a title, a finding's text, code or a person's name.**

Jobs (Eolent's jobs module): `Reviews.Dispatch` every minute (W3), `Reviews.ReapStalled` every five minutes (X2). Neither has a working-day calendar: they run whenever the application runs.

## 8. Out of scope for this module

Which of these are planned as a commercial add-on is listed in the [README](../../README.md#what-is-open-and-what-is-planned-as-commercial).

- Writing anything to a code host (comments, statuses, checks, reactions), reading mentions on the code host, and any limit on the number of automatic reviews: other add-ons, through section 4.8.
- Running the reviewed code, its tests or its build.
- Learning from earlier reviews (memory per repository), standards repositories, checks of database contracts, security reviews, and searches across repositories.
- Hosting reviews for several organisations: Branchyard is single-tenant.
- Importing the history of another review tool.

## 9. What this module needs from `sources`

`sources` offers today, per pull request: its id, the project's id and name, the clone address, the kind of source, the number, the title, the source branch, the head commit, the state and whether it is from a fork; and its events carry the new head commit. This module needs more, and each item is a change to Branchyard's `sources` (its PRD, its Contracts and their package), made there and released before the part of this module that uses it:

| # | Need | Used by | Until it exists |
|---|---|---|---|
| N1 | The **target branch** of a pull request in the lookup. **Offered** by `sources` (its K2) | X3, X5 | Nothing works that compares with the target branch: the worker cannot compute the change. Needed before the first real review (the fake reviewer does not need it) |
| N2 | Whether a pull request is a **draft**, where the host reports it. **Offered** by `sources` (its R9 and K2, and the flag on its `updated` event) | R3 rule 5 | Rule 5 allows every pull request |
| N3 | The **build status** of a head commit (each check's name and state). **Not offered for now** (decided 2026-12-14: out of scope of `sources`, its section 8) | W1, W2 | Runs do not wait for checks (W1) |
| N4 | A way for the API to hand the worker a **read-only clone credential** of one project for one run. **Offered** by `sources` as its clone credential lookup (its K6, `ICloneCredentialLookup`), called by the API with the purpose `review` | X3, X4 | The worker can only clone repositories that need no credential |

## 10. Open questions

1. **N4: how the credential leaves `sources`.** *Answered 2026-12-14:* `sources` offers a narrow lookup (its K6): for an active project it answers the clone address and credential, only when the clone address is on the source's own host, audited with the project and the purpose, never cached and never in an operation, log or event. The API calls it per run and hands the answer to the worker (X4). The alternative, an API process that proxies the clone, was not taken. The lookup is specified in [eolent/eolent-branchyard#20](https://github.com/eolent/eolent-branchyard/pull/20) and built in the change that follows it; this module uses it once it is released.
2. **Is the clone credential read-only?** A code host account that can only read is the installation's choice, not something this module can check. The documentation of an installation states it; the worker never asks for more than to read.
3. **Can a resolution follow a finding to the next run?** Matching a finding of one run to one of the next (same file, close lines, similar title) is possible but can be wrong. Left out until people ask for it.
4. **The worker's database login.** The worker writes no event and no result (X7), but Eolent has one database login per application, so a worker taken over through the code it reads could still write rows of this module or of the platform's outbox, for example a forged `reviews.run.completed`. E2 limits the harm (sinks read the stored run, not the event, and treat findings as untrusted), but a forged row in this module's tables would still reach them. The full answer is a second, narrower login for the worker (claim and heartbeat on `ReviewRun` only), when the platform supports one. If the platform cannot switch the delivery of events off for the worker process, the worker process has no event handlers registered, so it never calls a sink.
5. **How long runs and findings are kept.** Kept for now; a pruning job with a setting when the table grows.

## 11. Enforced by

| Requirement | Check |
|---|---|
| T1, R4, X1, OC1 | Unique indexes and the partial unique index of the [ERD](../erd/reviews.md), and a test where two requests for the same pull request race |
| R3, R5, R6, W1, W2, OC2 | **Table tests** of the start rules and of the outcome precedence: one row per case, pure functions with no database. They include a run being stopped: it does not block a manual run (rule 6) or a newer head |
| R1, R2, R7, T2, T3, T4, F1, F2, F3, X6, X8 | Domain and acceptance tests of the module, with the fake reviewer and a fake of the `sources` Contracts |
| X3, X4 | A test that the worker's process has no key ring, that the internal endpoint answers only the worker, and that no log line, row, file in the clone or event contains the credential or the key |
| X2 | Tests of the reaper: a run failed for a reason that may pass is repeated once, by the reaper only, through the start rules; a final reason, a closed pull request, a newer head or a run already in progress gets no repeat; a second pass does nothing |
| X5 | A test with a `.reviewbot.yaml` that differs between the target branch and the head: the target branch's is used |
| X7, E2 | A test that a run's terminal state and its event are written together by the API, that the API refuses a result for a run the sender did not claim, that a result sink is called from the API's handler and never from the worker, and that a sink gets the stored run, not the event's content |
| F4 | Tests of the copy text in the web project, one per optional line |
| F5, section 7 | A test that no event, audit entry or log line carries a finding's text |
| S1, S2 | A test that the key is a secret setting and the LLM client is registered with the address check |
| C1 | The black-box conformance suite for concurrency and idempotency |
| Permissions, events, jobs | The module manifest, validated by the manifest checks |
