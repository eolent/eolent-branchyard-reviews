import { describe, expect, it } from "vitest";
import { concernText, concernsText, location, oneConcernText } from "./index.ts";
import type { CopiedFinding } from "./index.ts";

const bare: CopiedFinding = {
    severity: "warning",
    title: "A concern",
    file: "src/a.cs",
    startLine: 3,
    endLine: 5,
    type: null,
    category: null,
    confidence: null,
    comment: "Why it matters.",
    evidence: null,
    verification: null,
    suggestedFix: null,
};

describe("F4 the copy text of a finding", () => {
    it("has the number, the severity, the title, the location and the comment when nothing optional is set", () => {
        expect(concernText(bare, 1)).toBe("1. [warning] A concern\n   src/a.cs:3-5\n   Why it matters.");
    });

    it("writes every line of PRD F4 for a complete finding", () => {
        const full: CopiedFinding = {
            ...bare,
            severity: "critical",
            type: "bug",
            category: "correctness",
            confidence: 0.9,
            evidence: "Line 4 reads it twice.",
            verification: "Run the test.",
            suggestedFix: "Read it once.",
        };
        expect(concernText(full, 2)).toBe(
            [
                "2. [critical] A concern",
                "   src/a.cs:3-5 · bug · correctness · confidence 0.90",
                "   Why it matters.",
                "   Evidence: Line 4 reads it twice.",
                "   Verify: Run the test.",
                "   Suggested fix:",
                "   Read it once.",
            ].join("\n"),
        );
    });

    it("adds the type only when the reviewer gave one", () => {
        expect(concernText({ ...bare, type: "bug" }, 1)).toContain("   src/a.cs:3-5 · bug\n");
        expect(concernText({ ...bare, type: " " }, 1)).toContain("   src/a.cs:3-5\n");
    });

    it("adds the category only when the reviewer gave one", () => {
        expect(concernText({ ...bare, category: "security" }, 1)).toContain("   src/a.cs:3-5 · security\n");
    });

    it("writes the confidence with two decimals, and leaves it out when there is none", () => {
        expect(concernText({ ...bare, confidence: 1 }, 1)).toContain(" · confidence 1.00\n");
        expect(concernText({ ...bare, confidence: 0 }, 1)).toContain(" · confidence 0.00\n");
        expect(concernText(bare, 1)).not.toContain("confidence");
    });

    it("adds the evidence line only when there is evidence", () => {
        expect(concernText({ ...bare, evidence: "It is null." }, 1)).toMatch(/\n {3}Evidence: It is null\.$/);
        expect(concernText(bare, 1)).not.toContain("Evidence:");
    });

    it("adds the verify line only when there is something to verify", () => {
        expect(concernText({ ...bare, verification: "Check it." }, 1)).toMatch(/\n {3}Verify: Check it\.$/);
        expect(concernText(bare, 1)).not.toContain("Verify:");
    });

    it("adds the suggested fix, under its own heading, only when there is one", () => {
        expect(concernText({ ...bare, suggestedFix: "a();\nb();" }, 1)).toMatch(
            /\n {3}Suggested fix:\n {3}a\(\);\n {3}b\(\);$/,
        );
        expect(concernText(bare, 1)).not.toContain("Suggested fix:");
    });

    it("indents every line of a value of several lines under the number", () => {
        expect(concernText({ ...bare, comment: "First.\r\nSecond." }, 1)).toContain(
            "\n   First.\n   Second.",
        );
    });
});

describe("F4 the location", () => {
    it("is file:start-end for a range", () => {
        expect(location({ file: "a.cs", startLine: 3, endLine: 5 })).toBe("a.cs:3-5");
    });

    it("is file:line when both lines are the same or there is no end", () => {
        expect(location({ file: "a.cs", startLine: 4, endLine: 4 })).toBe("a.cs:4");
        expect(location({ file: "a.cs", startLine: 4, endLine: null })).toBe("a.cs:4");
    });

    it("is the file alone for a finding about the whole file", () => {
        expect(location({ file: "a.cs", startLine: null, endLine: null })).toBe("a.cs");
    });
});

describe("F4 Copy concerns and Copy one", () => {
    it("numbers the findings shown from 1, in the order shown, with a blank line between them", () => {
        const text = concernsText([bare, { ...bare, title: "Another", severity: "info" }]);
        expect(text).toBe(
            "1. [warning] A concern\n   src/a.cs:3-5\n   Why it matters.\n\n2. [info] Another\n   src/a.cs:3-5\n   Why it matters.\n",
        );
    });

    it("numbers the one finding copied 1", () => {
        expect(oneConcernText({ ...bare, title: "Only" })).toBe(
            "1. [warning] Only\n   src/a.cs:3-5\n   Why it matters.\n",
        );
    });
});
