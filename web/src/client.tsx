import { createContext, use } from "react";
import type { ReactNode } from "react";
import type { ReviewsClient } from "./api.ts";

const ClientContext = createContext<ReviewsClient | undefined>(undefined);

/** Thrown when a screen of the module is used without its client: a wiring mistake, never "no data". */
export class MissingClientError extends Error {
    constructor() {
        super("The reviews screens need a ReviewsClientProvider above them.");
        this.name = "MissingClientError";
    }
}

/** Gives the screens of the module the client of the backend (`createReviewsClient`). */
export function ReviewsClientProvider(props: {
    readonly client: ReviewsClient;
    readonly children?: ReactNode;
}): ReactNode {
    return <ClientContext value={props.client}>{props.children}</ClientContext>;
}

/** The client of the nearest provider. */
export function useClient(): ReviewsClient {
    const client = use(ClientContext);
    if (client === undefined) {
        throw new MissingClientError();
    }
    return client;
}
