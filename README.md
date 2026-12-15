# Branchyard Reviews

An add-on to [Branchyard](https://github.com/eolent/eolent-branchyard) that reviews the open pull requests of the repositories you enable with an LLM, and shows the concerns in Branchyard: a column in the pull request list, a review page, **Copy concerns** for pasting into a coding agent, and **another round** on demand. It reads pull requests through Branchyard's `sources` module and never writes to the code host.

Built on [Eolent](https://github.com/eolent/eolent) (.NET API and React web), like Branchyard. The design came first; the module is now being built in the steps of [the plan](docs/plans/first-build.md). It uses Branchyard's `sources` module only through the `Branchyard.Sources.Contracts` package from nuget.org.

- [PRD: Reviews](docs/prd/reviews.md): what the module must do
- [ERD: Reviews](docs/erd/reviews.md): its tables and how they stay consistent
- [Plan: the first build](docs/plans/first-build.md): the steps, each a pull request
- [Plan: the review prompt](docs/plans/review-prompt.md): the prompt of the LLM reviewer, its check pass and its evaluation

## Layout

- `src/Branchyard.Reviews/`: the module (five layers; `module.json` is its manifest) and `src/Branchyard.Reviews.Worker/`, the worker that claims runs and hands their results to the API.
- `openapi/reviews.v1.json`: the golden description of the module's API; `OpenApiTests` fails when the endpoints differ from it, and `EOLENT_UPDATE_OPENAPI=1` rewrites it (that run fails once on purpose).
- `eval/` and `src/Branchyard.Reviews.Eval/`: the evaluation of the reviewer (cases with known answers, the scoring, the runner); see [eval/README.md](eval/README.md).
- `web/`: the screens, a React module on the Eolent kit (`@branchyard/reviews-web`): the review targets, a target with the open pull requests of its project, and the review page of a pull request with its runs, the findings, **Copy concerns**, **Copy one** and **another round**; texts in English and Czech. Its client is generated from the golden description plus the read operations of Branchyard's `sources` it uses (`web/openapi/sources.v1.json`, refreshed with `pnpm api:refresh-sources`). `pnpm install && pnpm check` in `web/` runs everything CI runs there.

Licence: Apache-2.0.
