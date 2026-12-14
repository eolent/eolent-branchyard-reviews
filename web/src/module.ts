import type { ComponentType } from "react";
import type { ModuleRegistration } from "@eolent/core";
import { permissions } from "./permissions.ts";
import { ReviewPage } from "./review.tsx";
import { TargetPage, TargetsPage, reviewsPath, targetsPath } from "./targets.tsx";

/**
 * The frontend module of the reviews add-on: the targets, a target with its open pull requests, and the review page of a pull request, with the permissions of the backend manifest (`Reviews.*`).
 * Register it with `registry.register(reviewsModule())`, give the shell a `ReviewsClientProvider`, and register `reviewsMessages` in the message catalog. The screens also read projects and pull
 * requests of `sources`, so a person needs `Sources.PullRequests.Read` too (PRD section 6).
 */
export function reviewsModule(): ModuleRegistration<ComponentType> {
    return {
        name: "Reviews",
        routes: [
            {
                id: "reviews.targets",
                path: targetsPath,
                component: TargetsPage,
                permission: permissions.targetsRead,
            },
            {
                id: "reviews.target",
                path: `${targetsPath}/:id`,
                component: TargetPage,
                permission: permissions.targetsRead,
            },
            {
                id: "reviews.review",
                path: `${reviewsPath}/:id`,
                component: ReviewPage,
                permission: permissions.runsRead,
            },
        ],
        menu: [
            {
                id: "reviews.menu.targets",
                label: "reviews.menu.targets",
                route: "reviews.targets",
                order: 40,
                permission: permissions.targetsRead,
            },
        ],
    };
}
