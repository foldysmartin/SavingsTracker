namespace SavingsTracker.Authentication

open System
open Microsoft.Extensions.Configuration

/// The configured secret shared with the authenticator app, already checked to be well formed.
/// Formatting it as text shows only the type's name.
type AuthenticatorSecret

/// The ways the configured authenticator secret can be unusable.
type SecretError =
    /// Authentication:AuthenticatorSecret is absent or blank.
    | MissingSecret
    /// Authentication:AuthenticatorSecret is not Base32, does not end on a whole byte, or decodes to
    /// fewer than 16 bytes.
    | MalformedSecret

/// The ways an authenticator code can be refused.
type CodeError =
    /// The stored last used step is not a whole number. No code is accepted until it is corrected or
    /// removed.
    | MalformedLastUsedStep
    /// The code is not six digits, or is not the code of the current, previous or next step.
    | IncorrectCode
    /// The code is right, but it or a newer one has already been accepted.
    | CodeAlreadyUsed

module AuthenticatorCode =
    /// Reads Authentication:AuthenticatorSecret as Base32. Case, spaces and trailing padding are
    /// ignored. A secret with a missing last character is usually refused, but not always: some
    /// shortened secrets are valid Base32.
    val load: configuration: IConfiguration -> Result<AuthenticatorSecret, SecretError>

    /// Checks a six-digit time-based code (RFC 6238, HMAC-SHA1, 30-second steps) and accepts it at most
    /// once. Spaces around the code are ignored, and the codes of the previous and next step are
    /// accepted too. readLastUsedStepFromFile returns None when no code has been used;
    /// writeLastUsedStepToFile replaces the stored step, and is called only for an accepted code,
    /// before Ok is returned. An exception from either function reaches the caller. Calls within one
    /// process run one at a time, so parallel calls with the same code accept it once.
    val verify:
        secret: AuthenticatorSecret ->
        readLastUsedStepFromFile: (unit -> string option) ->
        writeLastUsedStepToFile: (string -> unit) ->
        now: DateTimeOffset ->
        code: string ->
            Result<unit, CodeError>
