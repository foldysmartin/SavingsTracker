# 0007 — XML documentation

## Status

Accepted

## Context

F# signature files in this repository declare the public surface (see
[0002](0002-fsharp-signature-contracts.md)). A declaration without a description tells a
caller the shape of a member but not what it means, and placeholder text ("TODO",
"summary", "gets or sets the thing") is worse than nothing because it looks like
documentation while carrying no information.

## Decision

Every public member in a `.fsi` carries an XML documentation comment with an accurate
summary of what it does. Documentation is written for the consumer of the API, describes
actual behavior, and contains no placeholder text or TODOs.

## Consequences

- The documentation file emitted by the build (`GenerateDocumentationFile=true`) is useful
  to callers and to tooling.
- Changing a member's behavior includes updating its summary in the same change.
- The rule is a review concern rather than a test, because judging whether a summary is
  accurate cannot be mechanized.
