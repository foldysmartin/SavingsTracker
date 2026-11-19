# 0001 — Compiler policy

## Status

Accepted

## Context

The repository mixes C# (the Blazor web app) and F# (the library and both test projects).
Warnings that are ignored in one language drift into the other, and a warning that nobody
acts on is effectively a suppressed diagnostic. F# also hides a set of correctness problems
behind warnings that are off by default.

## Decision

`Directory.Build.props` at the repository root sets, for every project:

- `TreatWarningsAsErrors=true`
- `MSBuildTreatWarningsAsErrors=true`
- `Nullable=enable`
- `WarnOn=1182;3218;3390;3511;3388;3389;3395;3551;3559;3560;3570;3579`

`WarnOn` is inert for C# projects and `Nullable` is inert for F# projects; both are set in
one place so neither language drifts from the policy. `GenerateDocumentationFile=true` is
set for `src/` projects by `src/Directory.Build.props`, which explicitly imports the root
file because MSBuild only auto-imports the closest `Directory.Build.props`.

## Consequences

- Builds fail on new warnings, so warnings must be fixed rather than suppressed.
- Weakening this policy — suppressing a warning, lowering a warning to a message, or
  dropping an entry from `WarnOn` — requires a new ADR that supersedes this one.
- Nullable reference types are checked in C#, and F# nullness checking is active, which
  makes nullable-returning BCL APIs (for example `Path.GetDirectoryName`) require explicit
  null handling.
