import { readFileSync, readdirSync } from "node:fs";
import { describe, expect, it } from "vitest";
import { reviewsMessages, severities } from "./index.ts";

const en = reviewsMessages.en ?? {};
const cs = reviewsMessages.cs ?? {};

// The keys the screens name literally, and the families they build from a code.
const sources = readdirSync(new URL(".", import.meta.url))
    .filter((file) => file.endsWith(".tsx") && !file.endsWith(".test.tsx"))
    .map((file) => readFileSync(new URL(file, import.meta.url), "utf8"))
    .join("\n");
const literal = [...sources.matchAll(/"(reviews\.[A-Za-z.]+)"/g)].map((match) => match[1] ?? "");
const families: Record<string, readonly string[]> = {
    "reviews.status.": [
        "waitingForChecks",
        "queued",
        "running",
        "completed",
        "failed",
        "skipped",
        "superseded",
        "cancelled",
    ],
    "reviews.trigger.": ["automatic", "manual"],
    "reviews.severity.": severities,
    "reviews.reason.": [
        "targetDisabled",
        "pullRequestClosed",
        "headNotCurrent",
        "sameHead",
        "fromFork",
        "draft",
        "runInProgress",
        "checksFailed",
        "stalled",
        "endpointUnreachable",
        "rateLimited",
        "credentialUnavailable",
        "cloneFailed",
        "invalidAnswer",
        "reviewerError",
        "newerHead",
        "cancelledByPerson",
        "other",
    ],
};

describe("the texts of the screens", () => {
    it("have every key the screens use, in English", () => {
        const used = [
            ...literal,
            "reviews.menu.targets",
            ...Object.entries(families).flatMap(([prefix, codes]) => codes.map((code) => prefix + code)),
        ];
        expect(used.filter((key) => !(key in en))).toEqual([]);
    });

    it("have the same keys in Czech as in English", () => {
        expect(Object.keys(cs).sort()).toEqual(Object.keys(en).sort());
    });

    it("start every key with reviews.", () => {
        expect(Object.keys(en).filter((key) => !key.startsWith("reviews."))).toEqual([]);
    });
});
