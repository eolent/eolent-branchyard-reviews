/** The permissions of the module's manifest (PRD section 6) that the screens check. */
export const permissions = {
    targetsRead: "Reviews.Targets.Read",
    targetsManage: "Reviews.Targets.Manage",
    runsRead: "Reviews.Runs.Read",
    runsRequest: "Reviews.Runs.Request",
    runsCancel: "Reviews.Runs.Cancel",
    findingsRead: "Reviews.Findings.Read",
    findingsResolve: "Reviews.Findings.Resolve",
    /** Of `sources`: the screens show the pull request and the project (PRD section 6). */
    pullRequestsRead: "Sources.PullRequests.Read",
} as const;
