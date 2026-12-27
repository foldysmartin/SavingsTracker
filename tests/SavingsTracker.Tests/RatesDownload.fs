namespace SavingsTracker.Tests

open System

/// What the tests that refresh exchange rates share.
module RatesDownload =
    /// Long enough that no download from a local stub reaches it, for tests that are not about the
    /// timeout.
    let generousTimeout = TimeSpan.FromSeconds 30.0
