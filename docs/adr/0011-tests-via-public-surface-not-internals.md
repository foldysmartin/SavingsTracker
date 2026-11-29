# 0011 — Tests use the public surface, not `InternalsVisibleTo`

## Status

Accepted

## Context

A test sometimes wants to reach a helper that is deliberately not part of a module's published
contract — the ECB feed parser in `SavingsTracker.Rates`, for example. The quickest way to
give the test project access is `InternalsVisibleTo` in the library's project file.

That opens every internal member of the assembly, not just the one under test. It also hides
which members the tests actually depend on, and it leaves a permanent build-file entry for a
single function that may disappear. Most importantly, it lets a test pass on behaviour that no
consumer of the library can invoke, which is the opposite of what a contract test should prove.

## Decision

Libraries do not grant `InternalsVisibleTo` to the test projects. A test that needs a private
helper exercises it through the public seam that calls it instead:

- Pure parsers are tested through the public function that uses them. `Rates.parseFeed` is
  reached through `Rates.refreshExchangeRates`, pointed at a local stub that serves a canned
  payload; the assertions read the stored snapshot back with `Rates.exchangeRates`.
- When the public result type does not carry the value a test needs, the value is added to
  that type rather than exposing the helper. `ExchangeRates` carries `OnDate` for exactly this
  reason, which is why no separate `lastRefreshed` accessor exists.

`RatesTests` is the first module to follow this rule; the same applies to any library added
later.

## Consequences

- The signature files stay the whole published contract ([0002](0002-fsharp-signature-contracts.md)),
  and every passing test proves behaviour a consumer can rely on.
- Tests that cover a parser pay for a stub server and a SQLite write, which is slower than a
  direct call but exercises the same code path the application runs.
- A result type may carry a value only the page or the tests read (such as `OnDate`); that is
  preferred over a second public accessor or a widened assembly surface.
- A library that genuinely needs to share code between production and tests should factor
  that code into a module both reference, rather than widen visibility.
