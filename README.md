# Branchyard Reviews

An add-on to [Branchyard](https://github.com/eolent/eolent-branchyard) that reviews the open pull requests of the repositories you enable with an LLM, and shows the concerns in Branchyard: a column in the pull request list, a review page, **Copy concerns** for pasting into a coding agent, and **another round** on demand. It reads pull requests through Branchyard's `sources` module and never writes to the code host.

Built on [Eolent](https://github.com/eolent/eolent) (.NET API and React web), like Branchyard. The design came first; the module is now being built in the steps of [the plan](docs/plans/first-build.md). It uses Branchyard's `sources` module only through the `Branchyard.Sources.Contracts` package from nuget.org.

- [PRD: Reviews](docs/prd/reviews.md): what the module must do
- [ERD: Reviews](docs/erd/reviews.md): its tables and how they stay consistent
- [Plan: the first build](docs/plans/first-build.md): the steps, each a pull request

Licence: Apache-2.0.
