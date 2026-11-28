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
