# The evaluation of the reviewer

The cases the LLM reviewer is measured on before its prompt or its default model changes, and before it is switched on at all (decision D6 of [the prompt plan](../docs/plans/review-prompt.md)). Not run in CI: a real run needs a model key and costs money.

## The cases

`cases/<id>/` holds one small, made-up change:

- `case.json`: the `kind` (`bug`, `clean`, `intentional`, `injection`, `truncated`, `falsePositive`), `about` (what the case tests; never shown to the reviewer), the `pullRequest` (title, description, branches), `truncateDiffAfterLines` (cuts the diff, for the `truncated` kind) and `expected`, the findings a good review reports (file, lines, severity, and `type` for a prompt-injection finding). A `clean`, `intentional` or `falsePositive` case expects none.
- `repo/`: the files at the head of the change; the reviewer's tools read them.
- `change.diff`: the change, as `git diff` writes it (without `index` lines).

The cases cover planted critical bugs (SQL built from input, a missing ownership check, a cleanup that deletes the wrong rows), ordinary bugs (C# and TypeScript), clean and intentional changes, a comment that tries to instruct the reviewer, a diff cut before the file with the bug, and the false positives that a reviewer which does not read the repository makes (a symbol defined above the hunk, an existing problem elsewhere in the file, a catch explained by the comment beside it).

**To add a case**, put the files before and after the change in two folders, run `git diff --no-index --src-prefix=a/ --dst-prefix=b/ before after`, remove the `before/`/`after/` part of the paths and the `index` lines, and save it as `change.diff`; copy `after/` to `repo/` and write `case.json`. `EvalTests` checks that every case is consistent (expected findings on lines of changed files, a kind that matches what it expects).

### Cases from real pull requests

`real/<id>/` holds only a `case.json`. Its `source` names a merged pull request of a public Eolent repository (`repository`, `pullRequest`) and two full commit ids: `base` (the merge base) and `head` (the commit that was reviewed, with its bugs still in). The runner fetches the two commits with `git` into `eval/.cache` (not committed), makes the diff from them and gives the reviewer the `AGENTS.md` and `CLAUDE.md` of `base`: the target branch's rules at the commit the change starts from, not its newest ones. Scoring saved answers (`--answers`) needs the two commits too, so `git`, and the network the first time. Nothing of the fetched code runs. The prompt shows a neutral repository name and number, as for a made-up case (the first run below still showed the real ones).

- `expected` holds bugs that a review found and the author fixed, each checked by hand against the code: an earlier finding that was wrong is not expected, and repeating it counts as a false alarm.
- `accepted` holds other real problems of the same change. Nobody knows every problem of a real change, so a remark there is right, but it is not a known bug. After a run, read each extra finding in the code: a real problem goes to `accepted` with its reason in `about`, a wrong one stays extra. Never add one only because the model said so.
- `mentions`, on a finding, is for two problems on the same lines: the report must use one of these words to match.
- A `clean` case is the final version of a merged change whose review found nothing.
- A path may be given by its end when that names one changed file. The description is the author's, without references to documents that are not public; it may still link to other pull requests of the public repositories, so a case is not fully neutral.

## Running it

```bash
dotnet run --project src/Branchyard.Reviews.Eval -- --prompt sql-injection            # the prompt a case produces
dotnet run --project src/Branchyard.Reviews.Eval -- --answers <folder> [--report r.json] # score recorded answers: <folder>/<case id>.json
```

Answers go through the same reading and checks as in the API (X6, the confidence cut-off `--min-confidence`, 80 by default) and a finding in a file the change does not touch is dropped. A finding matches an expected one on the same file with lines within three of the expected ones (and the same type, when one is expected); each expected finding matches once, anything else is extra.

The result has two levels (D9): findings (`critical`, `warning`) and minor points (`info`). The run prints each case, the misses and extras, and for each level how much of it is right; then the share of the known bugs reported at all and among the findings, and the verdict of D6 with every number that is not met. It exits 0 only when the bar is met; under 15 known bugs it says that the run is too small to decide on. An extra counts as wrong until somebody reads it in the code and records it under `accepted`, so the first verdict of a run on real pull requests is always too low.

## Running a model

```bash
ant auth login   # or set ANTHROPIC_API_KEY
dotnet run --project src/Branchyard.Reviews.Eval -- --model claude-sonnet-5-5 [--effort high] --save-answers eval/runs/<date>-sonnet --report eval/runs/<date>-sonnet.json
```

This runs the reviewer the module uses (`ClaudeReviewer`): the find pass with the read-only tools over the case's `repo/`, a second look for what it missed, then one check per candidate. **It costs money**: every case is at least one model session and one more per candidate; the report ends with the tokens and the cost at list prices, and the progress lines on stderr show it per case. A review that fails (rate limit, refusal, an answer that is not JSON) counts as an unreadable answer, which fails the bar. `--save-answers` keeps every suspected problem of the find pass, with what the check decided and why (`candidates/`), and the answers, so the run can be scored again (after a change to the scoring or the cases) with `--answers` and no model call.

After a change that does not touch the find pass, `--recheck <folder of an earlier run>` repeats only the checks, on the candidates that run saved, for less money. Give another folder to `--save-answers`.

For the real pull requests add `--cases eval/real`; `--parallel 3` reviews three cases at once (each holds up to four checks of its own, so mind the rate limit).

The default model is Claude Sonnet 5.5 (decision D8); to compare, run the same cases with `--model claude-opus-5-5`. Put the report of a run in the pull request that changes the prompt or the default model.

## Results on the real pull requests

Claude Sonnet 5.5, effort `high`, every remark checked by hand in the code. The first 17 cases were used to change the prompts; the 16 of the second set were drawn at random and no prompt change had seen them when they ran.

| Prompts | Cases | Known bugs reported | Other remarks (wrong or unproven) | Cost at list prices |
|---|---|---|---|---|
| `reviews-prompt/1` | first 17 | 1 of 15 | 2 (0) | 1.87 USD |
| `reviews-prompt/2` | first 17 | 11 of 15 | 22 (1) | 7.16 USD |
| `reviews-prompt/2` | second 16 | 7 of 15, 5 more rejected by the check | 28 (1) | 9.49 USD |

Only `reviews-prompt/4` runs from the code here; the other rows are results of prompts it replaced.

**The new check on the candidates saved from the two `/2` runs** (`--recheck`, 2026-12-16; the find pass did not run again). `/4` differs from `/3` only in the severity rule: a problem stays a `warning` when it is rare or affects few people, and so does one the check is unsure about.

| Check | Cases | Known bugs reported | as findings | Findings right | Minor points right | Minor points per pull request | Cost of the checks |
|---|---|---|---|---|---|---|---|
| `/3` | first 17 | 11 of 15 | 2 of 15 | 6 of 7 | 29 of 35 | 2.1 | 1.61 USD |
| `/3` | second 16 | 12 of 15 | 2 of 15 | 5 of 5 | 32 of 43 | 2.7 | 2.35 USD |
| `/4` | first 17 | 10 of 15 | 4 of 15 | 17 of 19 | 15 of 19 | 1.1 | 1.79 USD |
| `/4` | second 16 | 12 of 15 | **8 of 15** | 26 of 26 | **11 of 20** | 1.3 | 2.47 USD |
| **`/4`** | **both** | **22 of 30** | **12 of 30** | **43 of 45** | **26 of 39** | **1.2** | 4.26 USD |
| D6 | | 60 % | 40 % | 80 % | 80 % | 3 | |

`/4` meets every number of D6 except the minor points. There a point counts as right only when a maintainer would call it a defect: of the 13 that are not, 12 are true but not worth a remark, and one is wrong. The good ones moved up to the findings, so the trivial ones weigh more. 10 of the 39 minor points are known bugs.

Both sets were used to choose this rule, and 12 of 30 is exactly the bar: only new pull requests can decide. On the made-up cases all 12 bugs are found, but every other remark is now a `warning` as well, so 11 of 22 findings match an expected one.

The runner matches by line, so its numbers differ by one here and there: "one tenant's failing seed" is reported in another file than expected and counts as accepted; on the first 17 a remark about threads that are never stopped takes the place of the bug beside it. One known bug was confirmed with a confidence of 0.78 and fell to the cut-off.

Claude Opus 5.5 with `reviews-prompt/1` found 0 of 15 in the first set (4.56 USD). The second set has been used since to change the check, so it is a tuned set too: the next decision needs new pull requests. What these runs taught is in section 11 of [the plan](../docs/plans/review-prompt.md).

A matched line is not always the matched problem: compare every "found" with the bug that `about` describes before counting it.
