namespace SavingsTracker.ArchitectureTests

open System.IO
open System.Text.RegularExpressions
open global.Xunit

/// Extracts the table prefixes an SQL text mentions, so a module's schema can be checked.
module internal SqlLiterals =
    let private tableReference =
        Regex(
            @"\b(?:create\s+table(?:\s+if\s+not\s+exists)?|insert\s+into|delete\s+from|from|join|update|table)\s+([A-Za-z_][A-Za-z0-9_]*)",
            RegexOptions.Compiled ||| RegexOptions.IgnoreCase
        )

    let private prefixOf (tableName: string) =
        match tableName.IndexOf '_' with
        | -1 -> None
        | index -> Some(tableName.Substring(0, index + 1).ToLowerInvariant())

    /// Returns the distinct table prefixes (e.g. "tx_", "ov_") in the SQL text, in first-seen
    /// order. Only names in a table position count, so column and index names are ignored.
    let tablePrefixes (source: string) : string list =
        tableReference.Matches source
        |> Seq.choose (fun matched -> prefixOf matched.Groups[1].Value)
        |> Seq.distinct
        |> List.ofSeq

module internal SchemaOwnership =
    let allowed =
        [
            "SavingsTracker.Savings.Transactions", set [ "tx_" ]
            "SavingsTracker.Accounts.Overview", set [ "ov_" ]
            "SavingsTracker.Accounts.Current", set [ "ca_" ]
            "SavingsTracker.Rates", set [ "er_" ]
            "SavingsTracker.Securities", set [ "se_" ]
            "SavingsTracker.Overview.Allocations", set [ "al_" ]
            "SavingsTracker.Users", set [ "us_" ]
            "SavingsTracker.EmergencyCash", set [ "ec_" ]
            "SavingsTracker.TargetAllocation", set [ "ta_" ]
            "SavingsTracker.SqliteBus", set [ "mq_" ]
            "SavingsTracker.Shared", Set.empty
            "SavingsTracker.Persistence", Set.empty
            "SavingsTracker.Messaging", Set.empty
            "SavingsTracker.Avanza.Import", Set.empty
            "SavingsTracker.Authentication.Credentials", Set.empty
            "SavingsTracker.Authentication.AuthenticatorCode", Set.empty
        ]
        |> Map.ofList

    /// Checks one project's SQL against the set of prefixes it owns.
    let failuresFor (project: FSharpProject) (owned: Set<string>) =
        [
            for file in project.CompileItems @ project.ResourceItems do
                for prefix in SqlLiterals.tablePrefixes (File.ReadAllText file) do
                    if not (Set.contains prefix owned) then
                        yield
                            sprintf
                                "%s: table prefix %s is outside this module's schema"
                                file
                                prefix
        ]

    let schemaFailures () =
        [
            for project in Discovery.libraryProjects () do
                match Map.tryFind project.Name allowed with
                | None ->
                    yield
                        sprintf
                            "%s is not declared in the schema ownership map"
                            project.Path
                | Some owned ->
                    yield! failuresFor project owned
        ]

module SchemaOwnershipTests =
    [<Fact>]
    let ``each module only mentions its own table prefix`` () =
        let failures = SchemaOwnership.schemaFailures ()
        Assert.True(List.isEmpty failures, String.concat "\n" failures)

    [<Fact>]
    let ``the schema scan detects a table prefix outside the owned set`` () =
        let project =
            {
                Path = "probe.fsproj"
                Name = "SavingsTracker.Shared"
                OutputType = "Library"
                CompileItems = []
                ResourceItems = []
            }

        let sqlFile = Path.Combine(Path.GetTempPath(), "savingstracker-schema-probe.sql")
        File.WriteAllText(sqlFile, "create table ov_thing (id integer primary key);")

        try
            let probe = { project with ResourceItems = [ sqlFile ] }
            let failures = SchemaOwnership.failuresFor probe Set.empty
            Assert.False(List.isEmpty failures, "a foreign table prefix must be reported")
            Assert.Contains("ov_", failures |> List.head)
        finally
            File.Delete sqlFile

    [<Fact>]
    let ``the prefix scan ignores column and index names`` () =
        let prefixes =
            SqlLiterals.tablePrefixes (
                "create unique index if not exists ux_tx_natural on tx_transaction (user_name, account_name);"
                + " select adr_fee from tx_account where user_name = @user;"
            )

        Assert.Equal<string list>([ "tx_" ], prefixes)
