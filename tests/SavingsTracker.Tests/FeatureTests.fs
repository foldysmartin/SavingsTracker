namespace SavingsTracker.Tests

open global.Xunit
open TickSpec

module FeatureTests =
    let source =
        TickSpec.Xunit.AssemblyStepDefinitionsSource(System.Reflection.Assembly.GetExecutingAssembly())

    let private theories (resource: string) =
        source.ScenariosFromEmbeddedResource resource
        |> TickSpec.Xunit.MemberData.ofScenarios
        |> Seq.map (fun row -> [| row.[0] :> obj |])

    type ImportFeature() =
        static member Scenarios: seq<obj[]> = theories "SavingsTracker.Tests.Import.Features.Import.feature"

        [<Theory; MemberData(nameof ImportFeature.Scenarios)>]
        member _.``Import feature scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type VersioningFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Transactions.Features.Versioning.feature"

        [<Theory; MemberData(nameof VersioningFeature.Scenarios)>]
        member _.``Versioning feature scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type OverviewFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Overview.Features.Overview.feature"

        [<Theory; MemberData(nameof OverviewFeature.Scenarios)>]
        member _.``Overview feature scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario
