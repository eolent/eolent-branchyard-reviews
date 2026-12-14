import { useCallback } from "react";
import { useCulture } from "@eolent/shell";

/** A date and time written for the reader's culture; a value that is not a date is returned as it is, and none is an empty text. */
export function useDateTime(): (value: string | null | undefined) => string {
    const culture = useCulture();
    return useCallback(
        (value) => {
            if (value === null || value === undefined) {
                return "";
            }
            const time = new Date(value);
            return Number.isNaN(time.getTime())
                ? value
                : new Intl.DateTimeFormat(culture, { dateStyle: "medium", timeStyle: "short" }).format(time);
        },
        [culture],
    );
}

/** The short form of a commit (the first twelve characters), as code hosts show it. */
export function shortCommit(commit: string): string {
    return commit.slice(0, 12);
}

/** How long a run took, in whole seconds, from its start to its end; undefined when it did not start or has not ended. */
export function secondsTaken(run: {
    readonly startedAt: string | null;
    readonly finishedAt: string | null;
}): number | undefined {
    if (run.startedAt === null || run.finishedAt === null) {
        return undefined;
    }
    const seconds = Math.round(
        (new Date(run.finishedAt).getTime() - new Date(run.startedAt).getTime()) / 1000,
    );
    return Number.isNaN(seconds) || seconds < 0 ? undefined : seconds;
}
