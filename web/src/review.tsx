import { useState } from "react";
import type { ReactNode } from "react";
import { ifMatch } from "@eolent/api-client";
import { usePermission } from "@eolent/core/react";
import { ProblemAlert, useRouteParams, useT, useToast } from "@eolent/shell";
import { useChange, useResource } from "@eolent/shell/data";
import {
    Badge,
    Button,
    Card,
    CardContent,
    CardHeader,
    CardTitle,
    Choice,
    Code,
    Detail,
    DetailList,
    EmptyState,
    FormField,
    Inline,
    Link,
    Page,
    Section,
    Select,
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
import type { BadgeProps } from "@eolent/ui";
import { useClient } from "./client.tsx";
import { concernsText, location, oneConcernText } from "./copy.ts";
import { secondsTaken, shortCommit, useDateTime } from "./format.ts";
import { permissions } from "./permissions.ts";
import { inProgress, severities } from "./types.ts";
import type { FindingResponse, PullRequestResponse, RunResponse, Severity } from "./types.ts";

/** A link of the code host is shown only when it is an `http` or `https` address: a value from the host is never used as a `javascript:` link. */
export function safeHref(url: string | null | undefined): string | undefined {
    if (url === null || url === undefined) {
        return undefined;
    }
    try {
        const parsed = new URL(url);
        return parsed.protocol === "https:" || parsed.protocol === "http:" ? parsed.href : undefined;
    } catch {
        return undefined;
    }
}

/** The run the page opens with (PRD F1): the newest run of the pull request's current head, or the newest run when the current head has none. */
export function initialRun(runs: readonly RunResponse[], headCommit: string): RunResponse | undefined {
    return runs.find((run) => run.headCommit === headCommit) ?? runs[0];
}

const statusVariant = (status: string): BadgeProps["variant"] =>
    status === "completed"
        ? "success"
        : status === "failed"
          ? "destructive"
          : inProgress.includes(status)
            ? "secondary"
            : "outline";

const severityVariant = (severity: string): BadgeProps["variant"] =>
    severity === "critical" ? "destructive" : severity === "warning" ? "secondary" : "outline";

/** Copies a text to the clipboard and says so; a browser that refuses (no permission, not a secure page) is told too. */
function useCopy(): (text: string) => void {
    const t = useT();
    const toast = useToast();
    return (text) => {
        void navigator.clipboard.writeText(text).then(
            () => {
                toast.notify(t("reviews.copy.done"), "success");
            },
            () => {
                toast.notify(t("reviews.copy.failed"), "info");
            },
        );
    };
}

/**
 * The review page of a pull request (PRD F1 to F4, R2, R7): the pull request, the run of its current head with its summary and findings, the older runs, **another round** and **cancel**. The findings
 * can be filtered (unresolved, severity), marked resolved, and copied as plain text for a coding agent (**Copy concerns**, **Copy one**).
 */
export function ReviewPage(): ReactNode {
    const t = useT();
    const client = useClient();
    const { id = "" } = useRouteParams();
    const pullRequest = useResource(
        (signal) =>
            client.get("/api/v1/pull-requests/{pullRequestId}", { path: { pullRequestId: id }, signal }),
        [client, id],
    );
    return (
        <Page
            title={
                pullRequest.result.state === "done"
                    ? `#${String(pullRequest.result.value.number)} ${pullRequest.result.value.title}`
                    : t("reviews.review.title")
            }
            gap="xl"
        >
            {pullRequest.result.state === "loading" ? <Spinner label={t("shell.loading")} /> : null}
            {pullRequest.result.state === "failed" ? (
                <ProblemAlert problem={pullRequest.result.problem} onRetry={pullRequest.reload} />
            ) : null}
            {pullRequest.result.state === "done" ? <Review pullRequest={pullRequest.result.value} /> : null}
        </Page>
    );
}

function Review(props: { readonly pullRequest: PullRequestResponse }): ReactNode {
    const t = useT();
    const client = useClient();
    const { pullRequest } = props;
    const mayRequest = usePermission(permissions.runsRequest);
    const runs = useResource(
        (signal) => client.get("/api/v1/review-runs", { query: { pullRequestId: pullRequest.id }, signal }),
        [client, pullRequest.id],
    );
    const [chosen, setChosen] = useState<string | undefined>(undefined);
    const request = useChange();
    const href = safeHref(pullRequest.webUrl);
    const items = runs.result.state === "done" ? runs.result.value.items : [];
    const shown = items.find((run) => run.id === chosen) ?? initialRun(items, pullRequest.headCommit);
    return (
        <Stack gap="xl">
            <Inline gap="md" wrap>
                <Text as="span" mono>
                    {pullRequest.sourceBranch}
                </Text>
                <Text as="span" tone="muted">
                    {"→"}
                </Text>
                <Text as="span" mono>
                    {pullRequest.targetBranch}
                </Text>
                <Text as="span" tone="muted">
                    {t("reviews.review.head", { commit: shortCommit(pullRequest.headCommit) })}
                </Text>
                {pullRequest.state === "open" ? null : <Badge variant="outline">{pullRequest.state}</Badge>}
                {href === undefined ? null : (
                    <Link href={href} target="_blank" rel="noreferrer noopener">
                        {t("reviews.review.openOnHost")}
                    </Link>
                )}
                {mayRequest && pullRequest.state === "open" ? (
                    <Button
                        disabled={request.pending}
                        onClick={() => {
                            void request
                                .run(
                                    (key) =>
                                        client.post("/api/v1/review-runs", {
                                            body: { pullRequestId: pullRequest.id },
                                            headers: { "Idempotency-Key": key },
                                        }),
                                    { create: true, success: t("reviews.review.requested") },
                                )
                                .then((run) => {
                                    if (run !== undefined) {
                                        setChosen(run.id);
                                        runs.reload();
                                    }
                                });
                        }}
                    >
                        {t("reviews.review.anotherRound")}
                    </Button>
                ) : null}
            </Inline>
            {request.problem === undefined ? null : <ProblemAlert problem={request.problem} />}
            {runs.result.state === "loading" ? <Spinner label={t("shell.loading")} /> : null}
            {runs.result.state === "failed" ? (
                <ProblemAlert problem={runs.result.problem} onRetry={runs.reload} />
            ) : null}
            {runs.result.state === "done" && shown === undefined ? (
                <EmptyState>{t("reviews.review.noRun")}</EmptyState>
            ) : null}
            {shown === undefined ? null : (
                <RunCard
                    key={shown.id}
                    run={shown}
                    current={shown.headCommit === pullRequest.headCommit}
                    onChanged={runs.reload}
                />
            )}
            {items.length > 1 ? (
                <Section title={t("reviews.runs.title")} level={2}>
                    <RunsTable
                        runs={items}
                        shown={shown?.id}
                        hasMore={runs.result.state === "done" && runs.result.value.hasMore}
                        onShow={setChosen}
                    />
                </Section>
            ) : null}
        </Stack>
    );
}

function RunsTable(props: {
    readonly runs: readonly RunResponse[];
    readonly shown: string | undefined;
    readonly hasMore: boolean;
    readonly onShow: (id: string) => void;
}): ReactNode {
    const t = useT();
    const dateTime = useDateTime();
    return (
        <Stack>
            <Table aria-label={t("reviews.runs.title")}>
                <TableHeader>
                    <TableRow>
                        <TableHead>{t("reviews.field.created")}</TableHead>
                        <TableHead>{t("reviews.field.head")}</TableHead>
                        <TableHead>{t("reviews.field.trigger")}</TableHead>
                        <TableHead>{t("reviews.field.state")}</TableHead>
                        <TableHead>{t("reviews.field.actions")}</TableHead>
                    </TableRow>
                </TableHeader>
                <TableBody>
                    {props.runs.map((run) => (
                        <TableRow key={run.id}>
                            <TableCell nowrap>{dateTime(run.createdAt)}</TableCell>
                            <TableCell>
                                <Text as="span" mono>
                                    {shortCommit(run.headCommit)}
                                </Text>
                            </TableCell>
                            <TableCell>{t(`reviews.trigger.${run.trigger}`)}</TableCell>
                            <TableCell>
                                <Badge variant={statusVariant(run.status)}>
                                    {t(`reviews.status.${run.status}`)}
                                </Badge>
                            </TableCell>
                            <TableCell>
                                {run.id === props.shown ? (
                                    <Text as="span" tone="muted">
                                        {t("reviews.runs.shown")}
                                    </Text>
                                ) : (
                                    <Button
                                        variant="outline"
                                        size="sm"
                                        onClick={() => {
                                            props.onShow(run.id);
                                        }}
                                    >
                                        {t("reviews.runs.show")}
                                    </Button>
                                )}
                            </TableCell>
                        </TableRow>
                    ))}
                </TableBody>
            </Table>
            {props.hasMore ? <Text tone="muted">{t("reviews.runs.hasMore")}</Text> : null}
        </Stack>
    );
}

function RunCard(props: {
    readonly run: RunResponse;
    readonly current: boolean;
    readonly onChanged: () => void;
}): ReactNode {
    const t = useT();
    const client = useClient();
    const dateTime = useDateTime();
    const mayCancel = usePermission(permissions.runsCancel);
    const mayReadFindings = usePermission(permissions.findingsRead);
    const cancel = useChange();
    const { run } = props;
    const seconds = secondsTaken(run);
    return (
        <Card>
            <CardHeader>
                <CardTitle as="h2">
                    <Inline gap="sm" wrap>
                        {t(props.current ? "reviews.run.current" : "reviews.run.older", {
                            commit: shortCommit(run.headCommit),
                        })}
                        <Badge variant={statusVariant(run.status)}>{t(`reviews.status.${run.status}`)}</Badge>
                        {run.stopRequested && inProgress.includes(run.status) ? (
                            <Badge variant="outline">{t("reviews.run.stopping")}</Badge>
                        ) : null}
                    </Inline>
                </CardTitle>
            </CardHeader>
            <CardContent>
                <Stack gap="lg">
                    {run.reasonCode === null ? null : <Text>{reasonText(t, run.reasonCode)}</Text>}
                    {run.summary === null ? null : <Text>{run.summary}</Text>}
                    <DetailList columns={3}>
                        <Detail label={t("reviews.field.trigger")}>
                            {t(`reviews.trigger.${run.trigger}`)}
                        </Detail>
                        <Detail label={t("reviews.field.created")}>{dateTime(run.createdAt)}</Detail>
                        <Detail label={t("reviews.field.taken")}>
                            {seconds === undefined ? "-" : t("reviews.run.seconds", { count: seconds })}
                        </Detail>
                        <Detail label={t("reviews.target.model")}>{run.model ?? "-"}</Detail>
                        <Detail label={t("reviews.field.attempt")}>{String(run.attempt)}</Detail>
                        <Detail label={t("reviews.field.promptVersion")}>{run.promptVersion ?? "-"}</Detail>
                        <Detail label={t("reviews.field.tokens")}>
                            {run.inputTokens === null && run.outputTokens === null
                                ? "-"
                                : `${String(run.inputTokens ?? 0)} / ${String(run.outputTokens ?? 0)}`}
                        </Detail>
                    </DetailList>
                    {run.findingsDropped > 0 || run.findingsOverLimit > 0 ? (
                        <Text tone="muted">
                            {t("reviews.run.leftOut", {
                                dropped: run.findingsDropped,
                                overLimit: run.findingsOverLimit,
                            })}
                        </Text>
                    ) : null}
                    {run.notes === null ? null : <Text tone="muted">{run.notes}</Text>}
                    {mayCancel && inProgress.includes(run.status) && !run.stopRequested ? (
                        <Inline>
                            <Button
                                variant="outline"
                                disabled={cancel.pending}
                                onClick={() => {
                                    void cancel
                                        .run(
                                            () =>
                                                client.post("/api/v1/review-runs/{runId}/cancel", {
                                                    path: { runId: run.id },
                                                }),
                                            { success: t("reviews.run.cancelled") },
                                        )
                                        .then((done) => {
                                            if (done !== undefined) {
                                                props.onChanged();
                                            }
                                        });
                                }}
                            >
                                {t("reviews.run.cancel")}
                            </Button>
                        </Inline>
                    ) : null}
                    {cancel.problem === undefined ? null : <ProblemAlert problem={cancel.problem} />}
                    {run.status === "completed" && mayReadFindings ? <Findings run={run} /> : null}
                </Stack>
            </CardContent>
        </Card>
    );
}

function reasonText(
    t: (key: string, values?: Record<string, string | number>) => string,
    code: string,
): string {
    const key = `reviews.reason.${code}`;
    const text = t(key);
    // A code this version does not know (another module's start rule, a later reason) is shown as it is.
    return text === key ? t("reviews.reason.other", { code }) : text;
}

function Findings(props: { readonly run: RunResponse }): ReactNode {
    const t = useT();
    const client = useClient();
    const copy = useCopy();
    const [unresolved, setUnresolved] = useState(false);
    const [severity, setSeverity] = useState<Severity | "">("");
    const { result, reload } = useResource(
        (signal) =>
            client.get("/api/v1/review-runs/{runId}/findings", {
                path: { runId: props.run.id },
                query: {
                    ...(unresolved ? { unresolved: true } : {}),
                    ...(severity === "" ? {} : { severity }),
                },
                signal,
            }),
        [client, props.run.id, unresolved, severity],
    );
    const findings = result.state === "done" ? result.value.items : [];
    return (
        <Section
            title={t("reviews.findings.title")}
            level={3}
            actions={
                findings.length > 0 ? (
                    <Button
                        variant="outline"
                        onClick={() => {
                            copy(concernsText(findings));
                        }}
                    >
                        {t("reviews.findings.copyAll", { count: findings.length })}
                    </Button>
                ) : undefined
            }
        >
            <Inline gap="lg" wrap>
                <Choice
                    label={t("reviews.findings.unresolvedOnly")}
                    checked={unresolved}
                    onChange={(event) => {
                        setUnresolved(event.currentTarget.checked);
                    }}
                />
                <FormField label={t("reviews.field.severity")} htmlFor={`severity-${props.run.id}`}>
                    <Select
                        id={`severity-${props.run.id}`}
                        maxWidth="sm"
                        value={severity}
                        onChange={(event) => {
                            setSeverity(event.currentTarget.value as Severity | "");
                        }}
                    >
                        <option value="">{t("reviews.findings.allSeverities")}</option>
                        {severities.map((value) => (
                            <option key={value} value={value}>
                                {t(`reviews.severity.${value}`)}
                            </option>
                        ))}
                    </Select>
                </FormField>
            </Inline>
            {result.state === "loading" ? <Spinner label={t("shell.loading")} /> : null}
            {result.state === "failed" ? <ProblemAlert problem={result.problem} onRetry={reload} /> : null}
            {result.state === "done" && findings.length === 0 ? (
                <EmptyState>
                    {unresolved || severity !== ""
                        ? t("reviews.findings.noneShown")
                        : t("reviews.findings.none")}
                </EmptyState>
            ) : null}
            <Stack gap="lg">
                {findings.map((finding) => (
                    <FindingCard key={finding.id} finding={finding} onChanged={reload} />
                ))}
            </Stack>
        </Section>
    );
}

function FindingCard(props: {
    readonly finding: FindingResponse;
    readonly onChanged: () => void;
}): ReactNode {
    const t = useT();
    const client = useClient();
    const copy = useCopy();
    const mayResolve = usePermission(permissions.findingsResolve);
    const change = useChange();
    const { finding } = props;
    return (
        <Card>
            <CardHeader>
                <CardTitle as="h3">
                    <Inline gap="sm" wrap>
                        <Badge variant={severityVariant(finding.severity)}>
                            {t(`reviews.severity.${finding.severity}`)}
                        </Badge>
                        {finding.title}
                        {finding.isResolved ? (
                            <Badge variant="success">{t("reviews.findings.resolved")}</Badge>
                        ) : null}
                    </Inline>
                </CardTitle>
            </CardHeader>
            <CardContent>
                <Stack>
                    <Inline gap="sm" wrap>
                        <Code>{location(finding)}</Code>
                        {finding.type === null ? null : <Badge variant="outline">{finding.type}</Badge>}
                        {finding.category === null ? null : (
                            <Badge variant="outline">{finding.category}</Badge>
                        )}
                        {finding.confidence === null ? null : (
                            <Text as="span" tone="muted" size="sm">
                                {t("reviews.findings.confidence", { value: finding.confidence.toFixed(2) })}
                            </Text>
                        )}
                    </Inline>
                    <Text>{finding.comment}</Text>
                    {finding.evidence === null ? null : (
                        <Detail label={t("reviews.findings.evidence")} look="plain">
                            {finding.evidence}
                        </Detail>
                    )}
                    {finding.verification === null ? null : (
                        <Detail label={t("reviews.findings.verify")} look="plain">
                            {finding.verification}
                        </Detail>
                    )}
                    {finding.suggestedFix === null ? null : (
                        <Detail label={t("reviews.findings.suggestedFix")} look="plain">
                            <Code boxed>{finding.suggestedFix}</Code>
                        </Detail>
                    )}
                    <Inline gap="sm">
                        <Button
                            variant="outline"
                            size="sm"
                            onClick={() => {
                                copy(oneConcernText(finding));
                            }}
                        >
                            {t("reviews.findings.copyOne")}
                        </Button>
                        {mayResolve ? (
                            <Button
                                variant="outline"
                                size="sm"
                                disabled={change.pending}
                                onClick={() => {
                                    void change
                                        .run(
                                            () =>
                                                client.patch("/api/v1/review-findings/{findingId}", {
                                                    path: { findingId: finding.id },
                                                    body: { isResolved: !finding.isResolved },
                                                    headers: { "If-Match": ifMatch(finding) },
                                                }),
                                            { success: null },
                                        )
                                        .then((done) => {
                                            if (done !== undefined) {
                                                props.onChanged();
                                            }
                                        });
                                }}
                            >
                                {t(
                                    finding.isResolved
                                        ? "reviews.findings.unresolve"
                                        : "reviews.findings.resolve",
                                )}
                            </Button>
                        ) : null}
                    </Inline>
                    {change.problem === undefined ? null : <ProblemAlert problem={change.problem} />}
                </Stack>
            </CardContent>
        </Card>
    );
}
