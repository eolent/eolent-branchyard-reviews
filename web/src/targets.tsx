import { useState } from "react";
import type { ReactNode } from "react";
import { ifMatch } from "@eolent/api-client";
import { usePermission } from "@eolent/core/react";
import { ProblemAlert, RecordLink, useRouteParams, useT } from "@eolent/shell";
import { useChange, useList, useResource } from "@eolent/shell/data";
import { Fields, FormActions } from "@eolent/shell/forms";
import type { FieldSpec, Values } from "@eolent/shell/forms";
import {
    Badge,
    Button,
    Dialog,
    EmptyState,
    Inline,
    LoadMore,
    Page,
    Section,
    Spinner,
    Stack,
    Table,
    TableBody,
    TableCell,
    TableHead,
    TableHeader,
    TableRow,
    Text,
} from "@eolent/ui";
import type { ReviewsClient } from "./api.ts";
import { useClient } from "./client.tsx";
import { useDateTime } from "./format.ts";
import { permissions } from "./permissions.ts";
import type { ProjectResponse, TargetResponse } from "./types.ts";

/** The base path of the targets pages. */
export const targetsPath = "/reviews/targets";
/** The base path of the review page of a pull request. */
export const reviewsPath = "/reviews/pull-requests";

const pageSize = 100;

// The projects of `sources` (the first 100), for their names: the reviews API knows a project by its id only.
function useProjects(client: ReviewsClient) {
    return useResource(
        (signal) => client.get("/api/v1/projects", { query: { limit: pageSize }, signal }),
        [client],
    );
}

function projectName(projects: readonly ProjectResponse[] | undefined, id: string): string {
    return projects?.find((project) => project.id === id)?.name ?? id.slice(0, 8);
}

/** The options of a target as the fields of a form (PRD T2); the texts are kept as the form edits them. */
function optionSpecs(t: (key: string) => string): readonly FieldSpec[] {
    return [
        { name: "isEnabled", label: t("reviews.target.isEnabled"), type: "checkbox" },
        {
            name: "automaticReviews",
            label: t("reviews.target.automaticReviews"),
            help: t("reviews.target.automaticReviewsHelp"),
            type: "checkbox",
        },
        {
            name: "reviewForksAutomatically",
            label: t("reviews.target.reviewForksAutomatically"),
            help: t("reviews.target.reviewForksAutomaticallyHelp"),
            type: "checkbox",
        },
        {
            name: "waitForChecks",
            label: t("reviews.target.waitForChecks"),
            help: t("reviews.target.waitForChecksHelp"),
            type: "checkbox",
        },
        {
            name: "ignoredChecks",
            label: t("reviews.target.ignoredChecks"),
            help: t("reviews.target.ignoredChecksHelp"),
            maxLength: 500,
            wide: true,
        },
        {
            name: "model",
            label: t("reviews.target.model"),
            help: t("reviews.target.modelHelp"),
            maxLength: 200,
        },
    ];
}

const flag = (value: boolean): string => (value ? "true" : "false");

/** The values of the option fields for a target (or the defaults of T2 for a new one). */
export function optionValues(target: TargetResponse | undefined): Values {
    return {
        isEnabled: flag(target?.isEnabled ?? true),
        automaticReviews: flag(target?.automaticReviews ?? true),
        reviewForksAutomatically: flag(target?.reviewForksAutomatically ?? false),
        waitForChecks: flag(target?.waitForChecks ?? true),
        ignoredChecks: target?.ignoredChecks ?? "",
        model: target?.model ?? "",
    };
}

/** The body of a create or a merge patch from the option fields; an empty text is `null` (none: the installation's default model, no ignored check). */
export function optionBody(values: Values): {
    isEnabled: boolean;
    automaticReviews: boolean;
    reviewForksAutomatically: boolean;
    waitForChecks: boolean;
    ignoredChecks: string | null;
    model: string | null;
} {
    const text = (name: string): string | null => {
        const value = (values[name] ?? "").trim();
        return value === "" ? null : value;
    };
    return {
        isEnabled: values.isEnabled === "true",
        automaticReviews: values.automaticReviews === "true",
        reviewForksAutomatically: values.reviewForksAutomatically === "true",
        waitForChecks: values.waitForChecks === "true",
        ignoredChecks: text("ignoredChecks"),
        model: text("model"),
    };
}

/** The review targets (PRD T1 to T4): the projects whose pull requests are reviewed, with their options; a person with `Reviews.Targets.Manage` adds one. */
export function TargetsPage(): ReactNode {
    const t = useT();
    const client = useClient();
    const manage = usePermission(permissions.targetsManage);
    const projects = useProjects(client);
    const list = useList(
        (cursor, signal) =>
            client.get("/api/v1/review-targets", {
                query: cursor === undefined ? { limit: pageSize } : { limit: pageSize, cursor },
                signal,
            }),
        [client],
    );
    const [adding, setAdding] = useState(false);
    const known = projects.result.state === "done" ? projects.result.value.items : undefined;
    return (
        <Page
            title={t("reviews.targets.title")}
            gap="xl"
            actions={
                manage ? (
                    <Button
                        onClick={() => {
                            setAdding(true);
                        }}
                    >
                        {t("reviews.targets.add")}
                    </Button>
                ) : undefined
            }
        >
            <Text tone="muted">{t("reviews.targets.intro")}</Text>
            {list.problem === undefined ? null : (
                <ProblemAlert problem={list.problem} onRetry={list.reload} />
            )}
            {list.loading && list.items.length === 0 ? <Spinner label={t("shell.loading")} /> : null}
            {!list.loading && list.problem === undefined && list.items.length === 0 ? (
                <EmptyState>{t("reviews.targets.empty")}</EmptyState>
            ) : null}
            {list.items.length > 0 ? (
                <Table aria-label={t("reviews.targets.title")}>
                    <TableHeader>
                        <TableRow>
                            <TableHead>{t("reviews.field.project")}</TableHead>
                            <TableHead>{t("reviews.field.state")}</TableHead>
                            <TableHead>{t("reviews.target.automaticReviews")}</TableHead>
                            <TableHead>{t("reviews.target.model")}</TableHead>
                        </TableRow>
                    </TableHeader>
                    <TableBody>
                        {list.items.map((target) => (
                            <TableRow key={target.id}>
                                <TableCell>
                                    <RecordLink base={targetsPath} id={target.id}>
                                        {projectName(known, target.projectId)}
                                    </RecordLink>
                                </TableCell>
                                <TableCell>
                                    <Badge variant={target.isEnabled ? "success" : "outline"}>
                                        {t(
                                            target.isEnabled
                                                ? "reviews.target.enabled"
                                                : "reviews.target.disabled",
                                        )}
                                    </Badge>
                                </TableCell>
                                <TableCell>
                                    {t(target.automaticReviews ? "reviews.yes" : "reviews.no")}
                                </TableCell>
                                <TableCell>{target.model ?? t("reviews.target.defaultModel")}</TableCell>
                            </TableRow>
                        ))}
                    </TableBody>
                </Table>
            ) : null}
            <LoadMore
                hasMore={list.hasMore}
                loading={list.loading}
                onMore={list.more}
                label={t("reviews.more")}
                loadingLabel={t("shell.loading")}
            />
            <Dialog
                open={adding}
                title={t("reviews.targets.add")}
                onClose={() => {
                    setAdding(false);
                }}
            >
                {adding ? (
                    <NewTarget
                        projects={(known ?? []).filter(
                            (project) => !list.items.some((target) => target.projectId === project.id),
                        )}
                        onCreated={() => {
                            setAdding(false);
                            list.reload();
                        }}
                        onCancel={() => {
                            setAdding(false);
                        }}
                    />
                ) : null}
            </Dialog>
        </Page>
    );
}

function NewTarget(props: {
    readonly projects: readonly ProjectResponse[];
    readonly onCreated: () => void;
    readonly onCancel: () => void;
}): ReactNode {
    const t = useT();
    const client = useClient();
    const change = useChange();
    const [values, setValues] = useState<Values>(() => ({ projectId: "", ...optionValues(undefined) }));
    const [missing, setMissing] = useState(false);
    const specs: readonly FieldSpec[] = [
        {
            name: "projectId",
            label: t("reviews.field.project"),
            help: t("reviews.targets.projectHelp"),
            type: "select",
            required: true,
            options: [
                { value: "", label: t("reviews.targets.chooseProject") },
                ...props.projects.map((project) => ({ value: project.id, label: project.name })),
            ],
        },
        ...optionSpecs(t),
    ];
    return (
        <form
            noValidate
            onSubmit={(event) => {
                event.preventDefault();
                const projectId = values.projectId ?? "";
                setMissing(projectId === "");
                if (projectId === "") {
                    return;
                }
                const body = { projectId, ...optionBody(values) };
                void change
                    .run(
                        (key) =>
                            client.post("/api/v1/review-targets", {
                                body,
                                headers: { "Idempotency-Key": key },
                            }),
                        { create: true },
                    )
                    .then((created) => {
                        if (created !== undefined) {
                            props.onCreated();
                        }
                    });
            }}
        >
            <Stack>
                <Fields
                    prefix="new-target"
                    specs={specs}
                    values={values}
                    errors={{
                        ...(missing ? { projectId: t("reviews.targets.projectRequired") } : {}),
                        ...change.fields,
                    }}
                    disabled={change.pending}
                    onChange={(name, value) => {
                        setValues({ ...values, [name]: value });
                        setMissing(false);
                    }}
                />
                {change.problem === undefined ? null : <ProblemAlert problem={change.problem} />}
                <FormActions>
                    <Button variant="outline" onClick={props.onCancel}>
                        {t("reviews.cancel")}
                    </Button>
                    <Button type="submit" disabled={change.pending}>
                        {t("reviews.targets.create")}
                    </Button>
                </FormActions>
            </Stack>
        </form>
    );
}

/** One review target: its options (changed with `If-Match`, PRD T2 and T3) and the open pull requests of its project, each linking to its review page. */
export function TargetPage(): ReactNode {
    const t = useT();
    const client = useClient();
    const { id = "" } = useRouteParams();
    const { result, reload } = useResource(
        (signal) => client.get("/api/v1/review-targets/{targetId}", { path: { targetId: id }, signal }),
        [client, id],
    );
    return (
        <Page title={t("reviews.target.title")} gap="xl">
            {result.state === "loading" ? <Spinner label={t("shell.loading")} /> : null}
            {result.state === "failed" ? <ProblemAlert problem={result.problem} onRetry={reload} /> : null}
            {result.state === "done" ? (
                <TargetDetail key={result.value.version} target={result.value} onSaved={reload} />
            ) : null}
        </Page>
    );
}

function TargetDetail(props: { readonly target: TargetResponse; readonly onSaved: () => void }): ReactNode {
    const t = useT();
    const client = useClient();
    const manage = usePermission(permissions.targetsManage);
    const change = useChange();
    const { target } = props;
    const [values, setValues] = useState<Values>(() => optionValues(target));
    const project = useResource(
        (signal) =>
            client.get("/api/v1/projects/{projectId}", { path: { projectId: target.projectId }, signal }),
        [client, target.projectId],
    );
    const name = project.result.state === "done" ? project.result.value.name : target.projectId.slice(0, 8);
    const deactivated = project.result.state === "done" && project.result.value.status === "deactivated";
    return (
        <Stack gap="xl">
            <Section title={name} level={2}>
                {deactivated ? <Text tone="muted">{t("reviews.target.projectDeactivated")}</Text> : null}
                <form
                    noValidate
                    onSubmit={(event) => {
                        event.preventDefault();
                        void change
                            .run(
                                () =>
                                    client.patch("/api/v1/review-targets/{targetId}", {
                                        path: { targetId: target.id },
                                        body: optionBody(values),
                                        headers: { "If-Match": ifMatch(target) },
                                    }),
                                { success: t("reviews.target.saved") },
                            )
                            .then((saved) => {
                                if (saved !== undefined) {
                                    props.onSaved();
                                }
                            });
                    }}
                >
                    <Stack>
                        <Fields
                            prefix="target"
                            specs={optionSpecs(t)}
                            values={values}
                            errors={change.fields}
                            disabled={!manage || change.pending}
                            onChange={(field, value) => {
                                setValues({ ...values, [field]: value });
                            }}
                        />
                        {change.stale ? <Text tone="muted">{t("reviews.target.stale")}</Text> : null}
                        {change.problem === undefined ? null : <ProblemAlert problem={change.problem} />}
                        {manage ? (
                            <FormActions>
                                <Button type="submit" disabled={change.pending}>
                                    {t("reviews.target.save")}
                                </Button>
                            </FormActions>
                        ) : null}
                    </Stack>
                </form>
            </Section>
            <ProjectPullRequests projectId={target.projectId} />
        </Stack>
    );
}

function ProjectPullRequests(props: { readonly projectId: string }): ReactNode {
    const t = useT();
    const client = useClient();
    const date = useDateTime();
    const list = useList(
        (cursor, signal) =>
            client.get("/api/v1/pull-requests", {
                filter: { projectId: props.projectId },
                query: cursor === undefined ? { limit: pageSize } : { limit: pageSize, cursor },
                signal,
            }),
        [client, props.projectId],
    );
    return (
        <Section title={t("reviews.pullRequests.title")} level={2}>
            {list.problem === undefined ? null : (
                <ProblemAlert problem={list.problem} onRetry={list.reload} />
            )}
            {list.loading && list.items.length === 0 ? <Spinner label={t("shell.loading")} /> : null}
            {!list.loading && list.problem === undefined && list.items.length === 0 ? (
                <EmptyState>{t("reviews.pullRequests.empty")}</EmptyState>
            ) : null}
            {list.items.length > 0 ? (
                <Table aria-label={t("reviews.pullRequests.title")}>
                    <TableHeader>
                        <TableRow>
                            <TableHead>{t("reviews.field.pullRequest")}</TableHead>
                            <TableHead>{t("reviews.field.branch")}</TableHead>
                            <TableHead>{t("reviews.field.author")}</TableHead>
                            <TableHead>{t("reviews.field.updated")}</TableHead>
                        </TableRow>
                    </TableHeader>
                    <TableBody>
                        {list.items.map((pullRequest) => (
                            <TableRow key={pullRequest.id}>
                                <TableCell>
                                    <RecordLink base={reviewsPath} id={pullRequest.id}>
                                        {`#${String(pullRequest.number)} ${pullRequest.title}`}
                                    </RecordLink>
                                </TableCell>
                                <TableCell>
                                    <Inline gap="sm" wrap>
                                        <Text as="span" mono>
                                            {pullRequest.sourceBranch}
                                        </Text>
                                        <Text as="span" tone="muted">
                                            {"→"}
                                        </Text>
                                        <Text as="span" mono>
                                            {pullRequest.targetBranch}
                                        </Text>
                                    </Inline>
                                </TableCell>
                                <TableCell>{pullRequest.authorName ?? ""}</TableCell>
                                <TableCell nowrap>
                                    {date(pullRequest.updatedAtHost ?? pullRequest.lastSeenAt)}
                                </TableCell>
                            </TableRow>
                        ))}
                    </TableBody>
                </Table>
            ) : null}
            <LoadMore
                hasMore={list.hasMore}
                loading={list.loading}
                onMore={list.more}
                label={t("reviews.more")}
                loadingLabel={t("shell.loading")}
            />
        </Section>
    );
}
