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

Today the runner scores **recorded** answers. Running a model directly comes with the model client and its tools (step 3b of the plan); then the real pull requests of the public Eolent repositories join the made-up cases.
