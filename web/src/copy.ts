import type { FindingResponse } from "./types.ts";

/** What the copy text needs of a finding. */
export type CopiedFinding = Pick<
    FindingResponse,
    | "severity"
    | "title"
    | "file"
    | "startLine"
    | "endLine"
    | "type"
    | "category"
    | "confidence"
    | "comment"
    | "evidence"
    | "verification"
    | "suggestedFix"
>;

const indent = "   ";

const blank = (value: string | null | undefined): value is null | undefined | "" =>
    value === null || value === undefined || value.trim() === "";

// A value of several lines keeps them, each indented under the number.
const lines = (value: string): string[] =>
    value
        .replace(/\r\n?/g, "\n")
        .split("\n")
        .map((line) => indent + line);

/** The location of a finding (PRD F4): `file:start-end` for a range, `file:line` when both lines are the same (or there is no end), `file` for the whole file. */
export function location(finding: Pick<CopiedFinding, "file" | "startLine" | "endLine">): string {
    const { file, startLine, endLine } = finding;
    if (startLine === null) {
        return file;
    }
    return endLine === null || endLine === startLine
        ? `${file}:${String(startLine)}`
        : `${file}:${String(startLine)}-${String(endLine)}`;
}

/** One finding as the text of PRD F4, numbered `number`; a line whose value is empty is left out. */
export function concernText(finding: CopiedFinding, number: number): string {
    const facts = [location(finding)];
    if (!blank(finding.type)) {
        facts.push(finding.type);
    }
    if (!blank(finding.category)) {
        facts.push(finding.category);
    }
    if (finding.confidence !== null) {
        facts.push(`confidence ${finding.confidence.toFixed(2)}`);
    }
    const out = [`${String(number)}. [${finding.severity}] ${finding.title}`, indent + facts.join(" · ")];
    if (!blank(finding.comment)) {
        out.push(...lines(finding.comment));
    }
    if (!blank(finding.evidence)) {
        out.push(...lines(`Evidence: ${finding.evidence}`));
    }
    if (!blank(finding.verification)) {
        out.push(...lines(`Verify: ${finding.verification}`));
    }
    if (!blank(finding.suggestedFix)) {
        out.push(indent + "Suggested fix:", ...lines(finding.suggestedFix));
    }
    return out.join("\n");
}

/** **Copy concerns** (PRD F4): the findings shown, numbered from 1 in the order shown, a blank line between them. */
export function concernsText(findings: readonly CopiedFinding[]): string {
    return findings.map((finding, index) => concernText(finding, index + 1)).join("\n\n") + "\n";
}

/** **Copy one** (PRD F4): one finding, numbered 1. */
export function oneConcernText(finding: CopiedFinding): string {
    return concernText(finding, 1) + "\n";
}
