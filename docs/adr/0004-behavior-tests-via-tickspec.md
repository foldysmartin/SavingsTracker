# 0004 — Behavior tests via TickSpec

## Status

Accepted

## Context

Behavior tests written directly in a unit-test framework encode intent in test names and
setup code, which makes it hard for anyone outside the implementation to read what the
system promises. The project already uses xUnit for structural checks, and duplicating
behavior tests there would blur the distinction between "the code behaves" and "the code is
shaped correctly".

## Decision

Behavior is described in Gherkin `.feature` files and executed by TickSpec, wired into the
xUnit runner through `TickSpec.Xunit` (`AssemblyStepDefinitionsSource`, `MemberData`, and
`XunitSerializableScenario`). xUnit is reserved for structural and harness concerns such as
`SavingsTracker.ArchitectureTests`.

Step definitions call public APIs only — never internal helpers — so a scenario that passes
proves something a consumer of the library can rely on.

## Consequences

- Each behavior lives in a readable feature file next to its steps.
- Scenarios run under the normal `dotnet test` invocation; no separate runner is needed.
- Steps must go through the public surface, which makes the signature files in
  [0002](0002-fsharp-signature-contracts.md) the contract that behavior tests exercise.
