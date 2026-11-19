# 0003 — Architecture tests as enforcement

## Status

Accepted

## Context

Conventions that live only in documentation decay: a reviewer misses one, a new project is
added without the rule applied to it, and the documentation quietly becomes wrong. Some
conventions are mechanically checkable, so review time is better spent elsewhere.

## Decision

`tests/SavingsTracker.ArchitectureTests` enforces structural conventions with xUnit facts:

- Projects are discovered dynamically by scanning `src/` for directories containing a single
  `.fsproj`. No project names are hardcoded, so new libraries are covered the moment they
  exist.
- A directory containing more than one `.fsproj` fails the suite with a clear message
  rather than being skipped or guessed at.
- Executable projects are skipped by reading `OutputType` from the project XML (`Exe` and
  `WinExe`); detection never relies on folder names.
- The checks themselves are the F# signature rules from
  [0002](0002-fsharp-signature-contracts.md): `.fsi` immediately before its `.fs`, unpaired
  files internal, and no `[<AutoOpen>]`.

## Consequences

- A convention that is in this suite cannot be forgotten: the build fails with the file
  path and the fix.
- Adding a rule means adding a fact and a test that proves the fact can fail.
- The test project reads `src/` from disk rather than referencing projects, so it stays
  independent of the code it polices.
