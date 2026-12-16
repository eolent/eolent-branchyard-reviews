# Branchyard Reviews

An add-on to [Branchyard](https://github.com/eolent/eolent-branchyard) that reviews the open pull requests of the repositories you enable with an LLM, and shows the concerns in Branchyard: a column in the pull request list, a review page, **Copy concerns** for pasting into a coding agent, and **another round** on demand. It reads pull requests through Branchyard's `sources` module and never writes to the code host.

Built on [Eolent](https://github.com/eolent/eolent) (.NET API and React web), like Branchyard. The design came first; the module is now being built in the steps of [the plan](docs/plans/first-build.md). It uses Branchyard's `sources` module only through the `Branchyard.Sources.Contracts` package from nuget.org.

- [PRD: Reviews](docs/prd/reviews.md): what the module must do
- [ERD: Reviews](docs/erd/reviews.md): its tables and how they stay consistent
- [Plan: the first build](docs/plans/first-build.md): the steps, each a pull request
- [Plan: the review prompt](docs/plans/review-prompt.md): the prompt of the LLM reviewer, its check pass and its evaluation

## What is open and what is planned as commercial

This module is open source and covers reading reviews in Branchyard with your own LLM key. The company behind Eolent plans a separate commercial add-on next to it. Nothing of that add-on is offered yet. This is the whole list for reviews: a feature for reviewing pull requests that is not on it is not reserved. For anything else, see the hub's [list of planned commercial add-ons](https://github.com/eolent/eolent/blob/main/docs/free-and-commercial.md#planned-commercial-add-ons).

| Planned as commercial | What it covers | What is open in this module |
|---|---|---|
| **Posting to the code host** | Comments, a check or a status, reactions, starting a review by a mention, and the rules on who may start one from the code host | The review page, **Copy concerns**, **another round**, and the result sinks, with which you can write your own |
| **Limits on the number of reviews** | A cap on automatic reviews and on further rounds per pull request | The rules on when a review starts (one per head, a newer head replaces an older one, reviews only on request), and the start rules, with which you can write your own |
| **More filters and a second model** | Filters that make reviews quieter, beyond those in this repository; switching to another model when the chosen one fails | The check of every finding in a session of its own, the confidence cut-off, the quote check, and the fallback that the LLM's own API offers |
| **Learning from earlier reviews** | Memory per repository, built from what was accepted and what was rejected | Findings that are still open are given to the next round |
| **Standards repositories** | Checking changes against rules kept in another repository | The instructions in `.reviewbot.yaml`, and the rules in the repository's own `AGENTS.md` and `CLAUDE.md` |
| **Database contract check** | Comparing the calls in the code with the schema of a database kept elsewhere | Code that calls a database is reviewed like any other code |
| **Security gate** | A separate security review and a check for known vulnerabilities in dependencies | Security problems that the normal review finds are reported like any other |
| **Impact across repositories** | Finding what a change breaks in other repositories | The reviewer reads the whole repository of the pull request |
| **Hosting for several customers** | Installations for several organisations, metering and cost reports | Each run records its model, its tokens and, when the endpoint reports it, its cost |
| **GitLab** | Reviews of merge requests on GitLab | The code hosts that Branchyard's `sources` module supports |

The rule for contributions and its limits are those of Eolent's [ADR 0028](https://github.com/eolent/eolent/blob/main/docs/adr/0028-commercial-features-and-contributions.md). We do not merge a feature on this list here, but you are free to publish it as your own add-on, and improvements to the extension points are welcome. A fix repairs a defect in something this repository already does, and it is never refused because of this list. A feature on the list does not become a fix because it also makes something safer. Nothing that is already open in this repository can be added to the list, and the list counts as it was when you opened your issue or pull request.

## Layout

- `src/Branchyard.Reviews/`: the module (five layers; `module.json` is its manifest) and `src/Branchyard.Reviews.Worker/`, the worker that claims runs and hands their results to the API.
- `openapi/reviews.v1.json`: the golden description of the module's API; `OpenApiTests` fails when the endpoints differ from it, and `EOLENT_UPDATE_OPENAPI=1` rewrites it (that run fails once on purpose).
- `eval/` and `src/Branchyard.Reviews.Eval/`: the evaluation of the reviewer (cases with known answers, the scoring, the runner); see [eval/README.md](eval/README.md).
- `web/`: the screens, a React module on the Eolent kit (`@branchyard/reviews-web`): the review targets, a target with the open pull requests of its project, and the review page of a pull request with its runs, the findings, **Copy concerns**, **Copy one** and **another round**; texts in English and Czech. Its client is generated from the golden description plus the read operations of Branchyard's `sources` it uses (`web/openapi/sources.v1.json`, refreshed with `pnpm api:refresh-sources`). `pnpm install && pnpm check` in `web/` runs everything CI runs there.

Licence: Apache-2.0.
