import { ApiError } from "@eolent/api-client";
import { createAccess } from "@eolent/core";
import { AccessProvider } from "@eolent/core/react";
import { I18nProvider, RouteProvider, ToastProvider, createTranslator, shellMessages } from "@eolent/shell";
import type { ReactNode } from "react";
import { beforeAll } from "vitest";
import type { ReviewsClient } from "./api.ts";
import { ReviewsClientProvider, reviewsMessages } from "./index.ts";
import type { FindingResponse, PullRequestResponse, RunResponse, TargetResponse } from "./types.ts";

/** jsdom has no `showModal` and `close` on a dialog: the stubs set the `open` attribute like a browser and fire the close event. */
export function stubDialogs(): void {
    beforeAll(() => {
        const proto = HTMLDialogElement.prototype as unknown as { showModal: () => void; close: () => void };
        proto.showModal = function (this: HTMLDialogElement) {
            this.setAttribute("open", "");
        };
        proto.close = function (this: HTMLDialogElement) {
            this.removeAttribute("open");
            this.dispatchEvent(new Event("close"));
        };
    });
}

export interface Call {
    readonly method: string;
    readonly path: string;
    readonly options: Record<string, unknown> | undefined;
}

/** The error the backend's problem details become: `status`, the `code` of the module and its title. */
export const problem = (status: number, code: string, title = "Refused"): ApiError =>
    new ApiError({ type: `urn:eolent:error:${code}`, title, status, code, traceId: "trace-1" });

/** A client that answers from a table of `METHOD path` to a function, and records every call. */
export function fakeClient(
    answers: Record<string, (options: Record<string, unknown> | undefined) => unknown>,
): {
    client: ReviewsClient;
    calls: Call[];
} {
    const calls: Call[] = [];
    const on =
        (method: string) =>
        (path: string, options?: Record<string, unknown>): Promise<unknown> => {
            calls.push({ method, path, options });
            const answer = answers[`${method} ${path}`];
            if (answer === undefined) {
                return Promise.reject(new Error(`unexpected ${method} ${path}`));
            }
            try {
                return Promise.resolve(answer(options));
            } catch (error) {
                return Promise.reject(error instanceof Error ? error : new Error("failed"));
            }
        };
    return {
        client: {
            get: on("GET"),
            post: on("POST"),
            put: on("PUT"),
            patch: on("PATCH"),
            delete: on("DELETE"),
        } as unknown as ReviewsClient,
        calls,
    };
}

/** The shell's providers around a screen: texts in the given culture, the given permissions, toasts, the route's parameters and the client. */
export function Wrapper(props: {
    readonly client: ReviewsClient;
    readonly permissions?: readonly string[];
    readonly culture?: string;
    readonly params?: Readonly<Record<string, string>>;
    readonly children: ReactNode;
}): ReactNode {
    const culture = props.culture ?? "en";
    const translator = createTranslator({
        culture,
        messages: reviewsMessages[culture] ?? {},
        fallback: shellMessages,
    });
    return (
        <I18nProvider translator={translator}>
            <AccessProvider
                access={createAccess({ tenantId: "t", permissions: props.permissions ?? [], features: {} })}
            >
                <ToastProvider>
                    <RouteProvider path="/" params={props.params ?? {}} navigate={() => undefined}>
                        <ReviewsClientProvider client={props.client}>{props.children}</ReviewsClientProvider>
                    </RouteProvider>
                </ToastProvider>
            </AccessProvider>
        </I18nProvider>
    );
}

const at = "2026-12-14T10:00:00Z";

export const target = (overrides: Partial<TargetResponse> = {}): TargetResponse => ({
    id: "t-1",
    projectId: "p-1",
    isEnabled: true,
    automaticReviews: true,
    reviewForksAutomatically: false,
    waitForChecks: true,
    ignoredChecks: null,
    model: null,
    createdAt: at,
    updatedAt: at,
    version: "v1",
    ...overrides,
});

export const pullRequest = (overrides: Partial<PullRequestResponse> = {}): PullRequestResponse => ({
    id: "pr-1",
    projectId: "p-1",
    number: 7,
    title: "A change",
    authorName: "Ann",
    sourceBranch: "feature",
    targetBranch: "main",
    headCommit: "bbbbbbbbbbbbbbbbbbbb",
    isFromFork: false,
    state: "open",
    webUrl: "https://code.example.test/o/r/pull/7",
    openedAt: at,
    updatedAtHost: at,
    closedAt: null,
    firstSeenAt: at,
    lastSeenAt: at,
    version: "v1",
    ...overrides,
});

export const run = (overrides: Partial<RunResponse> = {}): RunResponse => ({
    id: "r-1",
    projectId: "p-1",
    pullRequestId: "pr-1",
    pullRequestNumber: 7,
    headCommit: "bbbbbbbbbbbbbbbbbbbb",
    targetBranch: "main",
    baseCommit: null,
    isFromFork: false,
    trigger: "automatic",
    triggerSource: "event",
    requestedBy: null,
    status: "completed",
    reasonCode: null,
    attempt: 1,
    repeatOfRunId: null,
    queuedAt: at,
    startedAt: "2026-12-14T10:00:00Z",
    finishedAt: "2026-12-14T10:00:42Z",
    stopRequested: false,
    model: "fake",
    inputTokens: 10,
    outputTokens: 20,
    costUsd: null,
    promptVersion: "reviews-prompt/1",
    summary: "The summary of the review.",
    findingsDropped: 0,
    findingsOverLimit: 0,
    notes: null,
    createdAt: at,
    updatedAt: at,
    version: "v1",
    ...overrides,
});

export const finding = (overrides: Partial<FindingResponse> = {}): FindingResponse => ({
    id: "f-1",
    runId: "r-1",
    ordinal: 1,
    file: "src/a.cs",
    startLine: 3,
    endLine: 5,
    severity: "warning",
    confidence: null,
    type: null,
    category: null,
    title: "A concern",
    comment: "Why it matters.",
    evidence: null,
    verification: null,
    suggestedFix: null,
    isResolved: false,
    resolvedAt: null,
    resolvedBy: null,
    createdAt: at,
    updatedAt: at,
    version: "v1",
    ...overrides,
});
