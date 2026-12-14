import { createClientFor } from "@eolent/api-client";
import type { ClientOf, ClientOptions } from "@eolent/api-client";
import type { FilterableProperties } from "./generated/filterable.ts";
import type { SortableProperties } from "./generated/sortable.ts";
import type { components, operations, paths } from "./generated/schema.ts";

/**
 * The client of a Branchyard host with the reviews module: typed from `../openapi/reviews.v1.json` (the golden description of this module) and the reads of `sources` that the screens call
 * (`openapi/sources.v1.json`: projects and pull requests).
 */
export type ReviewsClient = ClientOf<paths, FilterableProperties, SortableProperties>;

/** Creates the client; the options are those of `createClient` of `@eolent/api-client`. */
export function createReviewsClient(options: ClientOptions): ReviewsClient {
    return createClientFor<paths, FilterableProperties, SortableProperties>(options);
}

export type {
    components as ReviewsComponents,
    FilterableProperties as ReviewsFilterableProperties,
    SortableProperties as ReviewsSortableProperties,
    operations as ReviewsOperations,
    paths as ReviewsPaths,
};
