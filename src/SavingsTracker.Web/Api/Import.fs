namespace Api

open System.IO
open Microsoft.AspNetCore.Http
open SavingsTracker.Avanza.Import

/// Reading the uploaded export off the request.
module Import =
    /// Reads the uploaded file as text. A missing or empty file is reported as a storage error.
    let readFile (form: IFormCollection) : Result<string, ImportError list> =
        let file = form.Files.GetFile "file"

        match Option.ofObj file with
        | Some uploaded when uploaded.Length > 0L ->
            use reader = new StreamReader(uploaded.OpenReadStream())
            Ok(reader.ReadToEnd())
        | _ -> Error [ ImportError.Storage "no file was uploaded" ]

    /// The failure class of one import error: input the export cannot supply, a conflict with what
    /// the account stores, or a failed save or lookup.
    let private classOf (error: ImportError) : SavingsTracker.Web.FailureClass =
        match error with
        | ImportError.ParseFailed _
        | ImportError.UnattachableAdr _
        | ImportError.RedemptionDisagreement _ -> SavingsTracker.Web.InvalidInput
        | ImportError.CurrencyMismatch _
        | ImportError.Oversell _
        | ImportError.VersionConflict _
        | ImportError.DuplicatesRemained
        | ImportError.ExchangeRate _ -> SavingsTracker.Web.Conflict
        | ImportError.UnresolvedSecurity(_, SavingsTracker.Securities.SecurityError.NotFound _)
        | ImportError.UnresolvedSecurity(_, SavingsTracker.Securities.SecurityError.UnsupportedCurrency _) ->
            SavingsTracker.Web.InvalidInput
        | ImportError.UnresolvedSecurity _
        | ImportError.Storage _ -> SavingsTracker.Web.Failed

    /// The class that decides the response when an import reports several errors.
    let failureOf (errors: ImportError list) : SavingsTracker.Web.FailureClass =
        errors |> List.map classOf |> SavingsTracker.Web.FailureClass.worst
