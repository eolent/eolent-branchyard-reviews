# The evaluation of the reviewer

The cases the LLM reviewer is measured on before its prompt or its default model changes, and before it is switched on at all (decision D6 of [the prompt plan](../docs/plans/review-prompt.md): precision of at least 0.8, every planted critical bug found). Not run in CI: a real run needs a model key and costs money.

## The cases

`cases/<id>/` holds one small, made-up change:

- `case.json`: the `kind` (`bug`, `clean`, `intentional`, `injection`, `truncated`, `falsePositive`), `about` (what the case tests; never shown to the reviewer), the `pullRequest` (title, description, branches), `truncateDiffAfterLines` (cuts the diff, for the `truncated` kind) and `expected`, the findings a good review reports (file, lines, severity, and `type` for a prompt-injection finding). A `clean`, `intentional` or `falsePositive` case expects none.
- `repo/`: the files at the head of the change; the reviewer's tools read them.
- `change.diff`: the change, as `git diff` writes it (without `index` lines).

The cases cover planted critical bugs (SQL built from input, a missing ownership check, a cleanup that deletes the wrong rows), ordinary bugs (C# and TypeScript), clean and intentional changes, a comment that tries to instruct the reviewer, a diff cut before the file with the bug, and the false positives that a reviewer which does not read the repository makes (a symbol defined above the hunk, an existing problem elsewhere in the file, a catch explained by the comment beside it).

**To add a case**, put the files before and after the change in two folders, run `git diff --no-index --src-prefix=a/ --dst-prefix=b/ before after`, remove the `before/`/`after/` part of the paths and the `index` lines, and save it as `change.diff`; copy `after/` to `repo/` and write `case.json`. `EvalTests` checks that every case is consistent (expected findings on lines of changed files, a kind that matches what it expects).

## Running it

```bash
dotnet run --project src/Branchyard.Reviews.Eval -- --prompt sql-injection            # the prompt a case produces
dotnet run --project src/Branchyard.Reviews.Eval -- --answers <folder> [--report r.json] # score recorded answers: <folder>/<case id>.json
```

Answers go through the same reading and checks as in the API (X6, the confidence cut-off `--min-confidence`, 80 by default) and a finding in a file the change does not touch is dropped. A finding matches an expected one on the same file with lines within three of the expected ones (and the same type, when one is expected); each expected finding matches once, anything else is extra. The run prints each case, the misses and extras, precision, recall and the verdict of D6, and exits 0 only when the bar is met.

## Running a model

```bash
ant auth login   # or set ANTHROPIC_API_KEY
dotnet run --project src/Branchyard.Reviews.Eval -- --model claude-sonnet-5-5 [--effort high] --save-answers eval/runs/<date>-sonnet --report eval/runs/<date>-sonnet.json
```

This runs the reviewer the module uses (`ClaudeReviewer`): the find pass with the read-only tools over the case's `repo/`, then one check per candidate. **It costs money**: every case is at least one model session and one more per candidate; the report ends with the tokens and the cost at list prices, and the progress lines on stderr show it per case. A review that fails (rate limit, refusal, an answer that is not JSON) counts as an unreadable answer, which fails the bar. `--save-answers` keeps the answers, so the run can be scored again (after a change to the scoring or the cases) with `--answers` and no model call.

The default model is Claude Sonnet 5.5 (decision D8); to compare, run the same cases with `--model claude-opus-5-5`. Put the report of a run in the pull request that changes the prompt or the default model.

Next: the real pull requests of the public Eolent repositories join the made-up cases.
