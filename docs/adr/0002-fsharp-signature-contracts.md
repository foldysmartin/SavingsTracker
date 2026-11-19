# 0002 — F# signature contracts

## Status

Accepted

## Context

F# exposes every top-level binding in a compiled file as public API unless it is marked
internal, and it silently allows a signature file to drift from its implementation. Without
a rule, a library's public surface grows by accident and reviewers cannot see it in one
place.

## Decision

In F# source projects under `src/`:

- Public surface is declared in a paired `.fsi` / `.fs` file pair, with the `.fsi` compiled
  immediately before its `.fs` in the project file.
- A compiled `.fs` with no signature file must be internal: every module, type, and
  top-level binding in it is marked `internal`.
- No `[<AutoOpen>]` on public modules; callers open modules explicitly.

These rules are enforced by `tests/SavingsTracker.ArchitectureTests` (see
[0003](0003-architecture-tests-as-enforcement.md)), not by review.

## Consequences

- The public API of each library is readable in its `.fsi` files.
- Adding a public member means editing the signature file first, which keeps the contract
  and the implementation in sync.
- Internal helper files stay signature-free, so the rule does not force ceremony where
  nothing is exported.
