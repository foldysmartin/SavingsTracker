# 0014 — Warning exemption for the mutation build

## Status

Accepted. Supersedes [0001](0001-compiler-policy.md) for the mutation build only.

## Context

Mutato adds a generated source file to every project it mutates. That file raises FS3559, "a type
has been implicitly inferred as 'obj'". The compiler policy turns the warning on and treats it as
an error, so Mutato could not build any library project. The file is not part of this repository
and cannot be fixed here.

## Decision

`scripts/mutate-changed.sh` sets `MSBuildWarningsNotAsErrors=FS3559` for the Mutato command alone.
No project file and no other command sets it.

The exemption is temporary. It is removed once a Mutato version generates code that does not raise
FS3559; versions 0.9.7 to 0.9.9 do.

## Consequences

- Library source can be mutation-tested.
- FS3559 in the repository's own code does not stop the mutation build. The build in `pr.yml`
  still fails on it, so it cannot reach `main` unnoticed.
- When Mutato is upgraded, try the run without the exemption first.
