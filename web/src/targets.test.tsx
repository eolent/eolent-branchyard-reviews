// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { TargetPage, TargetsPage, optionBody, optionValues, permissions } from "./index.ts";
import { Wrapper, fakeClient, problem, pullRequest, stubDialogs, target } from "./test-support.tsx";

afterEach(cleanup);
stubDialogs();

const projects = {
    items: [
        { id: "p-1", name: "app", status: "active" },
        { id: "p-2", name: "api", status: "active" },
    ],
    nextCursor: null,
};

describe("T2 the options of a target", () => {
    it("have the defaults of the PRD for a new target: enabled, automatic, forks off, wait for checks", () => {
        expect(optionBody(optionValues(undefined))).toEqual({
            isEnabled: true,
            automaticReviews: true,
            reviewForksAutomatically: false,
            waitForChecks: true,
            ignoredChecks: null,
            model: null,
        });
    });

    it("send an empty model or pattern as null and trim the texts", () => {
        expect(
            optionBody({ ...optionValues(undefined), model: "  gpt  ", ignoredChecks: " " }),
        ).toMatchObject({
            model: "gpt",
            ignoredChecks: null,
        });
    });
});

describe("T1 the targets page", () => {
    it("lists the targets with the names of their projects", async () => {
        const { client } = fakeClient({
            "GET /api/v1/projects": () => projects,
            "GET /api/v1/review-targets": () => ({
                items: [target(), target({ id: "t-2", projectId: "p-9", isEnabled: false })],
                nextCursor: null,
            }),
        });
        render(
            <Wrapper client={client} permissions={[permissions.targetsRead]}>
                <TargetsPage />
            </Wrapper>,
        );
        const table = await screen.findByRole("table", { name: "Review targets" });
        expect(within(table).getByRole("link", { name: "app" })).toBeTruthy();
        // A project sources does not list (yet) is shown by the start of its id.
        expect(within(table).getByRole("link", { name: "p-9" })).toBeTruthy();
        expect(within(table).getByText("Disabled")).toBeTruthy();
        expect(screen.queryByRole("button", { name: "Review a project" })).toBeNull();
    });

    it("adds a target for a project that is not one yet, with the defaults and an idempotency key", async () => {
        const { client, calls } = fakeClient({
            "GET /api/v1/projects": () => projects,
            "GET /api/v1/review-targets": () => ({ items: [target()], nextCursor: null }),
            "POST /api/v1/review-targets": () => target({ id: "t-2", projectId: "p-2" }),
        });
        render(
            <Wrapper client={client} permissions={[permissions.targetsRead, permissions.targetsManage]}>
                <TargetsPage />
            </Wrapper>,
        );
        fireEvent.click(await screen.findByRole("button", { name: "Review a project" }));
        const select = await screen.findByLabelText<HTMLSelectElement>(/Project/);
        // The project that is a target already is not offered.
        expect([...select.options].map((option) => option.value)).toEqual(["", "p-2"]);
        fireEvent.click(screen.getByRole("button", { name: "Start reviewing" }));
        expect(await screen.findByText("Choose the project to review.")).toBeTruthy();
        fireEvent.change(select, { target: { value: "p-2" } });
        fireEvent.click(screen.getByRole("button", { name: "Start reviewing" }));
        await waitFor(() => {
            expect(calls.some((call) => call.method === "POST")).toBe(true);
        });
        const post = calls.find((call) => call.method === "POST");
        expect(post?.options?.body).toEqual({ projectId: "p-2", ...optionBody(optionValues(undefined)) });
        expect((post?.options?.headers as Record<string, string>)["Idempotency-Key"]).toMatch(
            /[0-9a-f-]{36}/,
        );
    });

    it("shows the refusal of the backend", async () => {
        const { client } = fakeClient({
            "GET /api/v1/projects": () => projects,
            "GET /api/v1/review-targets": () => {
                throw problem(403, "Eolent.Forbidden", "You may not read the targets");
            },
        });
        render(
            <Wrapper client={client}>
                <TargetsPage />
            </Wrapper>,
        );
        expect(await screen.findByText("You may not read the targets")).toBeTruthy();
    });
});

describe("T2 T3 the page of a target", () => {
    const answers = (
        overrides: Record<string, (options: Record<string, unknown> | undefined) => unknown> = {},
    ) => ({
        "GET /api/v1/review-targets/{targetId}": () => target({ model: "m-1" }),
        "GET /api/v1/projects/{projectId}": () => ({ id: "p-1", name: "app", status: "active" }),
        "GET /api/v1/pull-requests": () => ({ items: [pullRequest()], nextCursor: null }),
        ...overrides,
    });

    it("saves the options with If-Match and lists the open pull requests of the project", async () => {
        const { client, calls } = fakeClient(
            answers({ "PATCH /api/v1/review-targets/{targetId}": () => target({ version: "v2" }) }),
        );
        render(
            <Wrapper
                client={client}
                permissions={[permissions.targetsRead, permissions.targetsManage]}
                params={{ id: "t-1" }}
            >
                <TargetPage />
            </Wrapper>,
        );
        const link = await screen.findByRole("link", { name: "#7 A change" });
        expect(link.getAttribute("href")).toBe("/reviews/pull-requests/pr-1");
        expect(calls.find((call) => call.path === "/api/v1/pull-requests")?.options?.filter).toEqual({
            projectId: "p-1",
        });
        fireEvent.click(screen.getByLabelText("Automatic reviews"));
        fireEvent.click(screen.getByRole("button", { name: "Save" }));
        await waitFor(() => {
            expect(calls.some((call) => call.method === "PATCH")).toBe(true);
        });
        const patch = calls.find((call) => call.method === "PATCH");
        expect(patch?.options?.headers).toEqual({ "If-Match": '"v1"' });
        expect(patch?.options?.body).toMatchObject({ automaticReviews: false, model: "m-1" });
    });

    it("is read only without Reviews.Targets.Manage", async () => {
        const { client } = fakeClient(answers());
        render(
            <Wrapper client={client} permissions={[permissions.targetsRead]} params={{ id: "t-1" }}>
                <TargetPage />
            </Wrapper>,
        );
        await screen.findByRole("link", { name: "#7 A change" });
        expect(screen.queryByRole("button", { name: "Save" })).toBeNull();
        expect(screen.getByLabelText<HTMLInputElement>("Automatic reviews").disabled).toBe(true);
    });

    it("says a deactivated project is treated as a disabled target", async () => {
        const { client } = fakeClient(
            answers({
                "GET /api/v1/projects/{projectId}": () => ({ id: "p-1", name: "app", status: "deactivated" }),
            }),
        );
        render(
            <Wrapper client={client} permissions={[permissions.targetsRead]} params={{ id: "t-1" }}>
                <TargetPage />
            </Wrapper>,
        );
        expect(await screen.findByText(/treated as a disabled target/)).toBeTruthy();
    });
});
