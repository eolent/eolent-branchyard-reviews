# ERD: Reviews

- **Module:** `reviews`, tenant-scoped (every table has a `tenantId`; in Branchyard's single-tenant deployment it always holds the built-in tenant)
- **PRD:** [Reviews](../prd/reviews.md). Requirement ids (R3, X1 and so on) refer to it.
- **Status:** Draft
- **Date:** 2026-12-14
- **Database:** PostgreSQL, the database of the Branchyard installation this add-on is part of

## 1. Diagram

```mermaid
erDiagram
    ReviewTarget ||--o{ ReviewRun : "reviewed by (projectId)"
    ReviewRun ||--o{ Finding : finds
    ReviewOutcome }o--|| ReviewRun : "set by (lastRunId)"
```

`ReviewTarget` and `ReviewRun` are linked by the **project's id**, a value of `sources`, not by a foreign key between them: a run keeps the project it was asked for even when its target changes. The only foreign keys are inside this module: `Finding.runId` to `ReviewRun`, and `ReviewOutcome.lastRunId` to `ReviewRun`. Every id of `sources` (`projectId`, `pullRequestId`) is a plain column with no foreign key (Eolent ADR 0009), and no other module or add-on has a foreign key to these tables.

## 2. Conventions of every table

| Column | Type | Meaning |
|---|---|---|
| `id` | uuid | Primary key, time-ordered (version 7) |
| `tenantId` | uuid | The tenant. Part of every unique index. Every query filters by it |
| `createdAt`, `updatedAt` | timestamp (UTC) | Maintained by the platform |
| `version` | text | Concurrency token (C1) |

**Tenant boundary in the keys.** Every table has a unique key `(tenantId, id)`, and every foreign key between tables of this module includes `tenantId`. The foreign keys below are written without it for readability; the implementation adds it.

There is no `legacyId`: nothing is imported into this module (PRD section 8).

## 3. Tables

### ReviewTarget

| Column | Type | Null | Notes |
|---|---|---|---|
| `projectId` | uuid | no | The project of `sources` (T1). No foreign key |
| `isEnabled` | bool | no | T3 |
| `automaticReviews` | bool | no | T2, default true |
| `reviewForksAutomatically` | bool | no | T2, default **false** |
| `waitForChecks` | bool | no | T2, default true; no effect until `sources` offers build status (W1) |
| `ignoredChecks` | text(500) | yes | A pattern of check names that W1 does not wait for |
| `model` | text(200) | yes | Null: the installation's default model (setting) |

Constraints: none beyond the types. Indexes: unique `(tenantId, projectId)` (T1).

A target is never deleted while a run names its project (T4); the module refuses the delete instead of relying on a foreign key, because a run references the project, not the target.

### ReviewRun

| Column | Type | Null | Notes |
|---|---|---|---|
| `projectId` | uuid | no | Of `sources`, copied when the run is asked for. No foreign key |
| `pullRequestId` | uuid | no | Of `sources`. No foreign key |
| `pullRequestNumber` | int | no | Snapshot, for the screens and the copy text when `sources` is slow |
| `headCommit` | text(64) | no | The commit reviewed |
| `targetBranch` | text(255) | yes | Snapshot when `sources` offers it (PRD N1) |
| `baseCommit` | text(64) | yes | The target branch's head the change was computed against, sent by the worker with its result (X3, X7) |
| `isFromFork` | bool | no | Snapshot (R3 rule 4) |
| `trigger` | text | no | `automatic` or `manual` |
| `triggerSource` | text | no | `event`, `ui` or `extension` |
| `requestedBy` | uuid | yes | The person's principal id for `ui`; null for `event` and `extension` |
| `status` | text | no | `waitingForChecks`, `queued`, `running`, `completed`, `skipped`, `failed`, `superseded` or `cancelled` |
| `reasonCode` | text(100) | yes | Why a run was `skipped`, `failed`, `superseded` or `cancelled`: a stable code. Skipped: `targetDisabled`, `pullRequestClosed` (rule 2, for a request of another add-on), `fromFork`, `draft`, `checksFailed`, or a code of another add-on's start rule, prefixed by the add-on's module name. Refused and never stored: `sameHead` (rule 3), `headNotCurrent` (rule 2: a request, or the reaper's repeat, for a head that is no longer current), `runInProgress` (rule 6, a manual run). Failed, **may pass** (repeated once, X2): `stalled`, `endpointUnreachable`, `rateLimited`. Failed, **final**: `credentialUnavailable` (the API could not hand a clone credential), `cloneFailed` (the clone or the target branch could not be fetched), `invalidAnswer` (the reviewer's answer could not be read), `reviewerError` (any other error of the reviewer). Superseded: `newerHead`. Cancelled: `pullRequestClosed`, `cancelledByPerson` |
| `attempt` | int | no | 1 for a new run; 2 for the one repeat of X2 |
| `repeatOfRunId` | uuid | yes | The failed run this one repeats (X2). Foreign key to ReviewRun |
| `repeatDecided` | bool | no | Set by the reaper once it has asked for this failed run's repeat, made or refused (X2) |
| `waitUntil` | timestamp | yes | While `waitingForChecks`: when W1 stops waiting |
| `queuedAt`, `startedAt`, `finishedAt` | timestamp | yes | |
| `claimedBy` | text(200) | yes | The worker instance that claimed it (X1) |
| `heartbeatAt` | timestamp | yes | Renewed by the worker while `running` (X1, X2) |
| `stopRequested` | bool | no | Set by R5, R6 and R7 while `running`; the worker reads it at its heartbeat |
| `stopReasonCode` | text(100) | yes | With `stopRequested`: the terminal state and reason the run ends with when it stops (`newerHead` ends it `superseded`; `pullRequestClosed` and `cancelledByPerson` end it `cancelled`) |
| `model` | text(200) | yes | The model asked (X8) |
| `inputTokens`, `outputTokens` | int | yes | X8 |
| `costUsd` | numeric(12,6) | yes | X8, when the endpoint reports it |
| `promptVersion` | varchar(50) | yes | X8, the version of the reviewer's prompt (`reviews-prompt/1`); null for a reviewer without one |
| `summary` | text(4000) | yes | The reviewer's summary of a completed run |
| `findingsDropped` | int | no | X6, the findings of the answer that failed the checks |
| `findingsOverLimit` | int | no | X6, the valid findings left out over the limit of 50; more than 0 means the list was cut |
| `notes` | text(1000) | yes | Things the run wants a person to know, for example that `.reviewbot.yaml` could not be read (X5). Never a secret, never the host's own error text |

Constraints:
- `trigger`, `triggerSource` and `status` in their sets; `attempt` in (1, 2); `pullRequestNumber` > 0; the counts >= 0.
- `trigger` and `triggerSource` agree: `event` only with `automatic`, `ui` only with `manual`; `extension` with either.
- `requestedBy` is not null exactly when `triggerSource` is `ui`.
- `reasonCode` is not null exactly when `status` is `skipped`, `failed`, `superseded` or `cancelled`.
- `claimedBy`, `startedAt` and `heartbeatAt` are not null when `status` is `running`.
- `finishedAt` is not null exactly when the status is terminal.
- `waitUntil` is not null when `status` is `waitingForChecks`.
- `stopReasonCode` is not null exactly when `stopRequested` is true.
- `repeatOfRunId` is not null exactly when `attempt` is 2.

Indexes:
- **unique `(tenantId, pullRequestId)` where `status` in (`waitingForChecks`, `queued`, `running`) and not `stopRequested`**: at most one run in progress per pull request that is not being stopped (R4, R3 rule 6). This partial index is what makes two decisions at the same moment safe (section 4).
- `(tenantId, status, queuedAt)` where `status = 'queued'`: the worker's claim (X1).
- `(tenantId, status, heartbeatAt)` where `status = 'running'`: the reaper (X2).
- `(tenantId, status, waitUntil)` where `status = 'waitingForChecks'`: the dispatch job (W3).
- `(tenantId, pullRequestId, headCommit, createdAt)`: the runs of a head (R3 rule 3, F1).
- unique `(tenantId, repeatOfRunId)` where `repeatOfRunId is not null`: a failed run is repeated at most once (X2).
- `(tenantId, finishedAt)` where `status = 'failed'` and `attempt = 1` and not `repeatDecided` and `reasonCode` in (`stalled`, `endpointUnreachable`, `rateLimited`): the reaper's runs to repeat (X2).

### Finding

| Column | Type | Null | Notes |
|---|---|---|---|
| `runId` | uuid | no | Foreign key to ReviewRun |
| `ordinal` | int | no | The order of X6 and F2 (severity, file, line), from 1 |
| `file` | text(500) | no | Path in the repository |
| `startLine`, `endLine` | int | yes | Lines of `file` at the head commit; both null for a finding about the whole file |
| `severity` | text | no | `critical`, `warning`, `info` or `nitpick` |
| `confidence` | numeric(3,2) | yes | 0.00 to 1.00 |
| `type` | text(50) | yes | The kind of concern as the reviewer names it (for example `bug`, `security`) |
| `category` | text(50) | yes | |
| `title` | text(300) | no | |
| `comment` | text(4000) | no | |
| `evidence` | text(4000) | yes | |
| `verification` | text(2000) | yes | What a person should check before acting on it |
| `suggestedFix` | text(8000) | yes | |
| `isResolved` | bool | no | F3 |
| `resolvedBy` | uuid | yes | Principal id of the person who resolved it |
| `resolvedAt` | timestamp | yes | |

Constraints: `severity` in its set; `ordinal` >= 1; `confidence` between 0 and 1; `startLine` >= 1 and `endLine` >= `startLine` when set, and both set or both null; `resolvedBy` and `resolvedAt` are not null exactly when `isResolved` is true.
Indexes: unique `(tenantId, runId, ordinal)`; `(tenantId, runId, severity)` for F2.

**Sensitive content.** `title`, `comment`, `evidence`, `verification` and `suggestedFix` can contain code of the reviewed repository (F5). They are not in any event or audit entry; the audit entry of a resolution names the finding's id, the run's id and the new state only.

A finding is written once, with its run's terminal state (X7), and afterwards only its resolution changes.

### ReviewOutcome

| Column | Type | Null | Notes |
|---|---|---|---|
| `pullRequestId` | uuid | no | Of `sources`. No foreign key |
| `headCommit` | text(64) | no | |
| `outcome` | text | no | `clean`, `findings`, `failed`, `skipped` or `superseded` |
| `lastRunId` | uuid | no | The run that set the outcome. Foreign key to ReviewRun |
| `criticalCount`, `warningCount`, `infoCount`, `nitpickCount` | int | no | Of the findings of `lastRunId`; all 0 unless `outcome` is `findings` |

Constraints: `outcome` in its set; the counts >= 0; `outcome` is `findings` exactly when the sum of the counts is greater than 0, and `clean` only when it is 0.
Indexes: unique `(tenantId, pullRequestId, headCommit)` (OC1); `(tenantId, pullRequestId, updatedAt)` for the newest outcome of a pull request (OC3, K1).

The precedence of OC2 (completed beats `failed`, `failed` beats `skipped`, `skipped` beats `superseded`) is **a rule of the application**, applied in the transaction of X7 with the row's `version`, not a constraint of the database.

## 4. Starting a run safely

Asking for a run (R1, R2, an extension's request, the reaper's repeat of X2) runs in **one transaction**. An event whose head already has a run of any state is ignored before step 1 (R1), except a draft that became ready whose head has only `skipped` runs with the reason `draft` (R3 rule 5), and a refusal by the same-head rule is not stored, so a `sameHead` run never exists:

1. Read the pull request and the project through the `sources` Contracts, the target, and the runs of the pull request that are in progress or belong to its head.
2. Apply the chain of start rules (R3): the module's own rules, then those of other add-ons, in a fixed order. They are pure functions of what step 1 read, which is what the table tests of the PRD exercise.
3. For a new head: mark the older head's `waitingForChecks` and `queued` runs `superseded` (reason `newerHead`), and set `stopRequested` on its `running` one (R5).
4. Insert the run: `waitingForChecks` (with `waitUntil`), `queued`, or `skipped` with the refusing rule's code (an automatic run refused by any rule but the same-head rule; a refused manual run or repeat inserts nothing, and a manual one answers the error code).
5. Write the events through the platform's outbox in the same transaction.

Two requests for the same pull request at the same moment both pass step 2; the **partial unique index** on runs in progress lets only one insert in step 4. The other's transaction fails on that index, and the request is decided again from step 1, where it now sees the winner's run: an automatic request for the same head is dropped (the same-head rule, not stored) or supersedes the winner if its head is newer; a manual one is refused (`runInProgress`); the reaper's repeat is dropped, because a run of the pull request is in progress already.

A `running` run of an older head cannot be ended in step 3, because its worker is still working; step 3 sets its `stopRequested`, which takes it **out of the partial index** in the same transaction, so the newer head's run can be inserted in step 4. The stopping run stays `running` until its worker sees the flag at its next heartbeat and reports the stop to the API, which ends it as `superseded` (its `stopReasonCode`) (or until the reaper finds it stalled and ends it the same way), and its partial result is discarded (R5). A manual request is refused while a run of the **same head** that is not being stopped is in progress (R3 rule 6); a run of an older head is superseded by step 3 first, for a manual request as for an automatic one.

## 5. The worker's claim and the hand-off

**Claim (X1).** The worker takes one run in a short transaction: the oldest `queued` row by `queuedAt`, locked with `FOR UPDATE SKIP LOCKED`, set to `running` with `claimedBy`, `startedAt` and `heartbeatAt`. Two workers never take the same row, and a worker never waits for another's lock. No work happens inside that transaction.

**Heartbeat.** Every minute while it works, the worker sets `heartbeatAt` on its run where `status = 'running'` and `claimedBy` is its own id, and reads `stopRequested`. Zero rows updated means the reaper or a person ended the run: the worker stops and discards what it has.

**Hand-off (X7).** The worker sends its result, or its failure with a reason code, to the API's internal endpoint with the run id and its instance id, authenticated with the worker process's credential (PRD X4); a call without that credential is refused before the run is read, and `claimedBy` is checked only after it. The **API process** checks the findings (X6) and ends the run in one transaction: the run's terminal state and counters, its findings, the outcome by the rules of OC2 (read with its `version`, retried on a conflict), and the events `reviews.run.completed` and, when the outcome changed, `reviews.outcome.changed`, in the platform's outbox. The update of the run is conditional on `status = 'running'` and `claimedBy` being the sender, so a run the reaper already failed is not completed late and a worker cannot end another's run. The worker writes nothing at the hand-off; only the API process writes results and events and calls result sinks (E2).

**Reaper (X2).** A job of the API process does two things on each pass. First it sets runs whose `heartbeatAt` is older than the run timeout to `failed` (`stalled`), or, for a run asked to stop, ends it as its `stopReasonCode` says, as its worker would have, each in the same kind of transaction as a hand-off (with the outcome and the event). Then it takes the failed runs that may pass and have no repeat (the partial index above) and asks for each repeat through section 4, with `attempt` 2, `repeatOfRunId` set and the failed run's trigger, trigger source and `requestedBy`: the start rules run, so a disabled target, a closed pull request or a head that is no longer current gets no repeat. This is the **only** path for repeats, whether the worker or the reaper failed the run, so a lost process never loses a repeat. Step 1 of section 4 already sees a run in progress, so the reaper normally drops the repeat before any insert, and sets `repeatDecided` in the same transaction as the repeat or the refusal. If the insert still collides with the partial unique index (a run started at the same moment), PostgreSQL rolls the whole transaction back, so the reaper sets `repeatDecided` in a **separate transaction** and drops the repeat. The unique index on `repeatOfRunId` makes a second pass do nothing. Either way the reaper asks for each failed run once, and a dropped repeat is not tried again.

## 6. Lookups and the contract

| Lookup | Served by |
|---|---|
| The column of the pull request list (OC3, K1 by many pull request ids) | `ReviewOutcome (tenantId, pullRequestId, updatedAt)` for the newest outcome, and the partial unique index on runs in progress for "waiting, queued or running" |
| The review page (F1) | `ReviewRun (tenantId, pullRequestId, headCommit, createdAt)`, then `Finding (tenantId, runId, ordinal)` |
| Unresolved and by severity (F2) | `Finding (tenantId, runId, severity)`; a run has at most 50 findings (X6), so filtering within a run needs no further index |
| Target of a project (T1, R1) | unique `ReviewTarget (tenantId, projectId)` |
| The dispatch job, the claim, the reaper | the three partial indexes on `ReviewRun.status` |

The module stores no name or title of `sources` other than the snapshots listed on `ReviewRun`; screens show names by asking `sources` for many ids at once (`IPullRequestLookup.GetManyAsync`, `IProjectLookup.GetManyAsync`).

## 7. What the worker's database login needs

The worker needs very little: it claims a `queued` run and renews its heartbeat and reads `stopRequested` on `ReviewRun` (section 5). It writes no finding, no outcome, no terminal state and no event (the API does, at the hand-off), and it reads nothing of `sources` (it asks the API for what it needs, X4).

**Risk while the login is shared.** Eolent has one database login per application today, so the worker's login can do much more than this: a worker taken over through the code it reads (the reviewer reads untrusted text of the repository, and the worker holds a clone credential and the LLM key in memory) could insert rows into this module's tables or a forged `reviews.run.completed` into the platform's outbox, and the API would deliver it to result sinks, which are code that may write to a code host. Until a narrower login exists the module limits this: sinks read the run, outcome and findings stored under the event's run id, never the event's content, and treat findings as untrusted text (PRD E2); the worker process registers no event handler. A forged row in this module's own tables is not stopped by that, which is why the narrower login (claim and heartbeat on `ReviewRun` only) is added as soon as the platform supports a second login for a process of the same application (PRD open question 4).
