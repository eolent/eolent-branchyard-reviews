# Contributing to eolent-branchyard-reviews

This repository follows the contribution rules of the hub: [CONTRIBUTING.md in eolent/eolent](https://github.com/eolent/eolent/blob/main/CONTRIBUTING.md). The points that matter here:

1. Keep pull requests small and focused on one change.
2. Sign off every commit with `git commit -s`. The DCO check in CI rejects commits without a `Signed-off-by` line ([ADR 0002](https://github.com/eolent/eolent/blob/main/docs/adr/0002-developer-certificate-of-origin.md)).
3. Write or change the PRD and the ERD in `docs/` before the code, and name tests after the PRD requirement they check.
4. Never commit secrets, credentials, internal host names or addresses, or personal data. A CI check ("Leak check") looks for known internal names; on a pull request from a fork it asks a maintainer to run it before the pull request can merge.
5. Before you build a new feature, check the [list of features planned as commercial](README.md#what-is-open-and-what-is-planned-as-commercial) and, for anything that is not about reviews, the hub's [list of planned commercial add-ons](https://github.com/eolent/eolent/blob/main/docs/free-and-commercial.md#planned-commercial-add-ons). A feature on one of them is not merged here. A fix is, and the README says what counts as one.

By contributing, you agree that your contributions are licensed under the Apache License 2.0.
