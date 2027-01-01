namespace SavingsTracker.Users

open System
open System.Reflection
open SavingsTracker.Shared
open SavingsTracker.Persistence
open SavingsTracker.Savings
open SavingsTracker.Accounts

module Users =
    let schemaScript: string =
        let assembly = Assembly.GetExecutingAssembly()

        use stream =
            assembly.GetManifestResourceStream("SavingsTracker.Users.Schema.sql")
            |> Option.ofObj
            |> Option.defaultWith (fun () -> failwith "The Users schema resource is missing.")

        use reader = new IO.StreamReader(stream)
        reader.ReadToEnd()

    /// Stores a user, unless an earlier account already did.
    let private store (database: Database) (user: NormalizedName) : unit =
        database.execute (
            "insert into us_user (user_name) values (@user) on conflict (user_name) do nothing",
            [ "@user", NormalizedName.value user :> obj ]
        )
        |> ignore

    let registerSavingsAccount (database: Database) (created: SavingsAccountCreated) : unit =
        store database created.AccountId.User

    let registerCurrentAccount (database: Database) (created: CurrentAccountCreated) : unit =
        store database created.AccountId.User

    let list (database: Query) : NormalizedName list =
        database.query ("select user_name from us_user order by user_name", [])
        |> List.map (fun row -> NormalizedName.parse (string row.["user_name"]) |> Result.defaultWith invalidOp)
