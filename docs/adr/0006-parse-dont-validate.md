# 0006 — Parse, don't validate

## Status

Accepted

## Context

Validation that runs after a value has entered the system leaves every downstream function
responsible for handling states that should never have existed. Each of those functions
must re-check the same rules, and the checks are easy to forget in one place and rely on in
another.

## Decision

Closed domains are modeled as discriminated unions so that illegal states cannot be
constructed, and conversion from raw input (strings, configuration, external data) happens
once at the boundary. Inner code accepts only the parsed types and never re-validates their
shape.

## Consequences

- Functions take the narrowest type that expresses their requirement, so their preconditions
  are visible in the signature.
- Boundary code carries the error handling for rejected input; everything inside can assume
  valid data.
- Adding a new case forces every `match` to be revisited, which surfaces the work at compile
  time instead of at test time.
