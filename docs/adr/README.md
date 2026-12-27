# Architecture Decision Records

These ADRs are the source of truth for how SavingsTracker is built. `AGENTS.md` and any
conventions elsewhere in the repository summarize them and defer to them; where a summary
and an ADR disagree, the ADR wins.

The records describe only what is valid now. When a decision changes, write the new decision in
its own ADR, or rewrite the existing one in place, and delete the text in other records that is no
longer valid. Do not mark text as superseded; Git keeps the history.

| Number | Title | Status |
|--------|-------|--------|
| [0001](0001-compiler-policy.md) | Compiler policy | Accepted |
| [0002](0002-fsharp-signature-contracts.md) | F# signature contracts | Accepted |
| [0003](0003-architecture-tests-as-enforcement.md) | Architecture tests as enforcement | Accepted |
| [0004](0004-behavior-tests-via-tickspec.md) | Behavior tests via TickSpec | Accepted |
| [0006](0006-parse-dont-validate.md) | Parse, don't validate | Accepted |
| [0007](0007-xml-documentation.md) | XML documentation | Accepted |
| [0008](0008-module-per-project-with-owned-schema.md) | Module per project with owned schema | Accepted |
| [0009](0009-sqlite-shared-file-schema-prefixes.md) | SQLite shared file with schema prefixes | Accepted |
| [0010](0010-giraffe-web-app.md) | Giraffe web app | Accepted |
| [0011](0011-tests-via-public-surface-not-internals.md) | Tests use the public surface | Accepted |
| [0012](0012-durable-messaging.md) | Durable messaging | Accepted |
| [0013](0013-quality-gates-and-test-databases.md) | Quality gates and test databases | Accepted |
| [0014](0014-mutation-build-warning-exemption.md) | Warning exemption for the mutation build | Accepted |
| [0015](0015-login.md) | Login | Accepted |
