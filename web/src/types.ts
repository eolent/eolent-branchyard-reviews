import type { ReviewsPaths } from "./api.ts";

type JsonBody<Op> = Op extends { responses: { 200: { content: { "application/json": infer B } } } }
    ? B
    : never;

/** A review target: a project of `sources` that is reviewed, with its options (PRD T1, T2). */
export type TargetResponse = JsonBody<ReviewsPaths["/api/v1/review-targets/{targetId}"]["get"]>;
/** One run of a review (PRD section 5): its status, reason, head and what the reviewer used. */
export type RunResponse = JsonBody<ReviewsPaths["/api/v1/review-runs/{runId}"]["get"]>;
/** One finding of a run (PRD F1 to F5). */
export type FindingResponse = JsonBody<
    ReviewsPaths["/api/v1/review-runs/{runId}/findings"]["get"]
>["items"][number];
/** A project of `sources`. */
export type ProjectResponse = JsonBody<ReviewsPaths["/api/v1/projects/{projectId}"]["get"]>;
/** A pull request of `sources`. */
export type PullRequestResponse = JsonBody<ReviewsPaths["/api/v1/pull-requests/{pullRequestId}"]["get"]>;

/** The severities, the most severe first (PRD F2). */
export const severities = ["critical", "warning", "info", "nitpick"] as const;
export type Severity = (typeof severities)[number];

/** The statuses of a run that is still in progress (it can be cancelled, R7). */
export const inProgress: readonly string[] = ["waitingForChecks", "queued", "running"];
