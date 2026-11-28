# 0001 — Compiler policy

## Status

Accepted

## Context

A warning that nobody acts on is effectively a suppressed diagnostic. F# also hides a set of
correctness problems behind warnings that are off by default; an unused value or a
non-exhaustive match passes silently unless those warnings are turned on and made to fail the
build.

## Decision

`Directory.Build.props` at the repository root sets, for every project:

- `TreatWarningsAsErrors=true`
- `MSBuildTreatWarningsAsErrors=true`
- `Nullable=enable`
- `WarnOn=1182;3218;3390;3511;3388;3389;3395;3551;3559;3560;3570;3579`

`Nullable` turns on F# nullness checking, which makes nullable-returning BCL APIs (for example
`Path.GetDirectoryName` and `IFormFile`) require explicit handling rather than producing a null
that surfaces later.

`GenerateDocumentationFile=true` is set for `src/` projects by `src/Directory.Build.props`, which
explicitly imports the root file because MSBuild only auto-imports the closest
`Directory.Build.props`.

## Consequences

- Builds fail on new warnings, so warnings must be fixed rather than suppressed.
- Weakening this policy — suppressing a warning, lowering a warning to a message, or dropping an
  entry from `WarnOn` — requires a new ADR that supersedes this one.
- Nullable-returning APIs need an explicit case for null, which keeps the failure local instead of
  letting a null travel into the domain.
