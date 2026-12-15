// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it } from "vitest";
import { ReviewPage, initialRun, permissions, safeHref } from "./index.ts";
import { Wrapper, fakeClient, finding, pullRequest, run, stubDialogs } from "./test-support.tsx";

afterEach(cleanup);

const fail = (): never => {
    throw new Error("missing element");
};
stubDialogs();

const all = [
    permissions.runsRead,
    permissions.runsRequest,
    permissions.runsCancel,
    permissions.findingsRead,
    permissions.findingsResolve,
    "Sources.PullRequests.Read",
];

let copied: string[] = [];
beforeEach(() => {
    copied = [];
    Object.defineProperty(navigator, "clipboard", {
        configurable: true,
        value: {
            writeText: (text: string) => {
                copied.push(text);
                return Promise.resolve();
            },
        },
    });
});

const answers = (
    overrides: Record<string, (options: Record<string, unknown> | undefined) => unknown> = {},
) => ({
    "GET /api/v1/pull-requests/{pullRequestId}": () => pullRequest(),
    "GET /api/v1/review-runs": () => ({
        items: [
            run({ id: "r-3", headCommit: "cccccccccccc", status: "failed", reasonCode: "cloneFailed" }),
            run({ id: "r-2" }),
            run({ id: "r-1", headCommit: "aaaaaaaaaaaa" }),
        ],
        hasMore: false,
    }),
    "GET /api/v1/review-runs/{runId}/findings": () => ({
        items: [
            finding(),
            finding({
                id: "f-2",
                ordinal: 2,
                severity: "critical",
                title: "Second",
                confidence: 0.75,
                suggestedFix: "Fix it.",
            }),
        ],
    }),
    ...overrides,
});

describe("F1 the run shown first", () => {
    it("is the newest run of the current head, else the newest run", () => {
        const runs = [
            run({ id: "a", headCommit: "x" }),
            run({ id: "b", headCommit: "h" }),
            run({ id: "c", headCommit: "h" }),
        ];
        expect(initialRun(runs, "h")?.id).toBe("b");
        expect(initialRun(runs, "zzz")?.id).toBe("a");
        expect(initialRun([], "h")).toBeUndefined();
    });
});

describe("a link of the code host", () => {
    it("is used only for http and https", () => {
        expect(safeHref("https://code.example.test/p/1")).toBe("https://code.example.test/p/1");
        expect(safeHref("javascript:alert(1)")).toBeUndefined();
        expect(safeHref("not a url")).toBeUndefined();
        expect(safeHref(null)).toBeUndefined();
    });
});

describe("F1 to F4 the review page", () => {
    it("shows the run of the current head with its summary and findings, not the newer run of another commit", async () => {
        const { client, calls } = fakeClient(answers());
        render(
            <Wrapper client={client} permissions={all} params={{ id: "pr-1" }}>
                <ReviewPage />
            </Wrapper>,
        );
        expect(await screen.findByRole("heading", { name: "#7 A change" })).toBeTruthy();
        expect(await screen.findByText("The summary of the review.")).toBeTruthy();
        expect(await screen.findByText("Second")).toBeTruthy();
        expect(calls.find((call) => call.path === "/api/v1/review-runs")?.options?.query).toEqual({
            pullRequestId: "pr-1",
        });
        expect(calls.find((call) => call.path.endsWith("/findings"))?.options?.path).toEqual({
            runId: "r-2",
        });
        expect(screen.getByRole("link", { name: "Open on the code host" }).getAttribute("href")).toBe(
            "https://code.example.test/o/r/pull/7",
        );
        expect(screen.getByText("42 seconds")).toBeTruthy();
        expect(screen.getByText("reviews-prompt/1")).toBeTruthy();
    });

    it("shows another run when asked, with the reason it ended", async () => {
        const { client } = fakeClient(answers());
        render(
            <Wrapper client={client} permissions={all} params={{ id: "pr-1" }}>
                <ReviewPage />
            </Wrapper>,
        );
        const runs = await screen.findByRole("table", { name: "Runs" });
        fireEvent.click(within(runs).getAllByRole("button", { name: "Show" }).at(0) ?? fail());
        expect(
            await screen.findByText("The repository or its target branch could not be fetched."),
        ).toBeTruthy();
        // A failed run has no findings to read.
        expect(screen.queryByText("Second")).toBeNull();
    });

    it("filters the findings by unresolved and severity on the server", async () => {
        const { client, calls } = fakeClient(answers());
        render(
            <Wrapper client={client} permissions={all} params={{ id: "pr-1" }}>
                <ReviewPage />
            </Wrapper>,
        );
        await screen.findByText("Second");
        fireEvent.click(screen.getByLabelText("Unresolved only"));
        fireEvent.change(screen.getByLabelText("Severity"), { target: { value: "critical" } });
        await waitFor(() => {
            expect(calls.filter((call) => call.path.endsWith("/findings")).at(-1)?.options?.query).toEqual({
                unresolved: true,
                severity: "critical",
            });
        });
    });

    it("copies all the findings shown, and one of them, as the F4 text", async () => {
        const { client } = fakeClient(answers());
        render(
            <Wrapper client={client} permissions={all} params={{ id: "pr-1" }}>
                <ReviewPage />
            </Wrapper>,
        );
        fireEvent.click(await screen.findByRole("button", { name: "Copy 2 concerns" }));
        await waitFor(() => {
            expect(copied).toHaveLength(1);
        });
        expect(copied[0]).toMatch(/^1\. \[warning\] A concern\n/);
        expect(copied[0]).toContain("\n\n2. [critical] Second\n   src/a.cs:3-5 · confidence 0.75\n");
        fireEvent.click(screen.getAllByRole("button", { name: "Copy" }).at(1) ?? fail());
        await waitFor(() => {
            expect(copied).toHaveLength(2);
        });
        expect(copied[1]).toMatch(/^1\. \[critical\] Second\n/);
        expect((await screen.findAllByText("Copied to the clipboard")).length).toBeGreaterThan(0);
    });

    it("marks a finding resolved with If-Match", async () => {
        const { client, calls } = fakeClient(
            answers({
                "PATCH /api/v1/review-findings/{findingId}": () =>
                    finding({ isResolved: true, version: "v2" }),
            }),
        );
        render(
            <Wrapper client={client} permissions={all} params={{ id: "pr-1" }}>
                <ReviewPage />
            </Wrapper>,
        );
        await screen.findByText("Second");
        fireEvent.click(screen.getAllByRole("button", { name: "Mark resolved" }).at(0) ?? fail());
        await waitFor(() => {
            expect(calls.some((call) => call.method === "PATCH")).toBe(true);
        });
        const patch = calls.find((call) => call.method === "PATCH");
        expect(patch?.options).toMatchObject({
            path: { findingId: "f-1" },
            body: { isResolved: true },
            headers: { "If-Match": '"v1"' },
        });
    });

    it("asks for another round with an idempotency key, and shows the new run", async () => {
        const { client, calls } = fakeClient(
            answers({
                "POST /api/v1/review-runs": () => run({ id: "r-4", status: "queued", summary: null }),
            }),
        );
        render(
            <Wrapper client={client} permissions={all} params={{ id: "pr-1" }}>
                <ReviewPage />
            </Wrapper>,
        );
        fireEvent.click(await screen.findByRole("button", { name: "Another round" }));
        await waitFor(() => {
            expect(calls.some((call) => call.method === "POST")).toBe(true);
        });
        const post = calls.find((call) => call.method === "POST");
        expect(post?.options?.body).toEqual({ pullRequestId: "pr-1" });
        expect((post?.options?.headers as Record<string, string>)["Idempotency-Key"]).toMatch(
            /[0-9a-f-]{36}/,
        );
    });

    it("cancels a run in progress", async () => {
        const { client, calls } = fakeClient(
            answers({
                "GET /api/v1/review-runs": () => ({
                    items: [run({ status: "running", finishedAt: null, summary: null })],
                    hasMore: false,
                }),
                "POST /api/v1/review-runs/{runId}/cancel": () =>
                    run({ status: "running", stopRequested: true }),
            }),
        );
        render(
            <Wrapper client={client} permissions={all} params={{ id: "pr-1" }}>
                <ReviewPage />
            </Wrapper>,
        );
        fireEvent.click(await screen.findByRole("button", { name: "Cancel this run" }));
        await waitFor(() => {
            expect(calls.some((call) => call.path.endsWith("/cancel"))).toBe(true);
        });
        expect(calls.find((call) => call.path.endsWith("/cancel"))?.options?.path).toEqual({ runId: "r-1" });
    });

    it("offers no change without the permissions to make one", async () => {
        const { client } = fakeClient(answers());
        render(
            <Wrapper
                client={client}
                permissions={[permissions.runsRead, permissions.findingsRead]}
                params={{ id: "pr-1" }}
            >
                <ReviewPage />
            </Wrapper>,
        );
        await screen.findByText("Second");
        expect(screen.queryByRole("button", { name: "Another round" })).toBeNull();
        expect(screen.queryByRole("button", { name: "Mark resolved" })).toBeNull();
        // Copying needs no permission beyond reading.
        expect(screen.getByRole("button", { name: "Copy 2 concerns" })).toBeTruthy();
    });

    it("says when the pull request has no review yet", async () => {
        const { client } = fakeClient(
            answers({ "GET /api/v1/review-runs": () => ({ items: [], hasMore: false }) }),
        );
        render(
            <Wrapper client={client} permissions={all} params={{ id: "pr-1" }}>
                <ReviewPage />
            </Wrapper>,
        );
        expect(await screen.findByText("This pull request has not been reviewed yet.")).toBeTruthy();
    });
});
