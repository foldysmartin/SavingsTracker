# 0013 — Quality gates and test databases

## Status

Accepted

## Context

Passing tests show that the code does what the tests ask, not that the tests ask enough. Line
coverage shows which code the tests never run, but a line can run without anything checking its
result. Mutation testing closes that gap: it changes the code in small ways and counts how many
changes make a test fail. Mutating every library on every pull request would take too long.

Tests also need one rule for when to share a database. A database per test hides the contention
the app meets in use, while sharing one everywhere lets tests that read data across accounts
change each other's results.

## Decision

### Quality gates

| Check | Workflow | Effect on a pull request |
|-------|----------|--------------------------|
| Build, with warnings as errors ([0001](0001-compiler-policy.md)) | `pr.yml` | Fails it |
| Behavior and architecture tests | `pr.yml` | Fails it |
| Mutation score below `thresholds.break` on the changed files | `mutation.yml` | Fails it |
| `thresholds.break` lower than on the base commit | `mutation.yml` | Fails it |
| Line and branch coverage | `pr.yml` | Reported only |

- `.mutato/config.json` lists every library project under `src/`; a new library is added to it.
  `SavingsTracker.Web` is left out. `SavingsTracker.Tests` is the suite that has to notice the
  mutants.
- `thresholds.break` starts at 75 and may only stay or rise.
- `scripts/mutate-changed.sh` mutates whole files, not only the changed lines, and only the
  library `.fs` files that differ from the base commit. With none, it passes without running
  Mutato.
- `mutation.yml` runs on pull requests to `main`, with read-only permissions and no secrets. The
  report is a workflow artifact.

### Test databases

- Tests share one database per test process, as [0009](0009-sqlite-shared-file-schema-prefixes.md)
  describes, and each test uses an account of its own.
- A test gets its own database only when another test could change its result, for example when it
  reads totals across every account, or changes exchange rates or a security's price. A comment at
  that database says why.
- A test that needs no database uses none.

## Consequences

- Touching a weakly tested file means raising that file's score to the threshold, even when the
  change itself is small.
- A pull request that targets another branch is not mutation-tested until it targets `main`.
- Coverage can fall without failing a pull request, so a reviewer has to read the report.
- Mutato adds a generated source file to the projects it mutates. That file raises FS3559, which
  the compiler policy turns into an error, so a run on library source stops in the build with exit
  code 1 until the conflict is resolved. Exempting that build changes 0001 and needs its own ADR.
