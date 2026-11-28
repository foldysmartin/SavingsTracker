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

    type InterestAndTaxFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Transactions.Features.InterestAndTax.feature"

        [<Theory; MemberData(nameof InterestAndTaxFeature.Scenarios)>]
        member _.``Interest and tax scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type CashKindsFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Overview.Features.CashKinds.feature"

        [<Theory; MemberData(nameof CashKindsFeature.Scenarios)>]
        member _.``Cash-only kind scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type BrokerListFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Overview.Features.BrokerList.feature"

        [<Theory; MemberData(nameof BrokerListFeature.Scenarios)>]
        member _.``Broker list scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type OversellingFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Transactions.Features.Overselling.feature"

        [<Theory; MemberData(nameof OversellingFeature.Scenarios)>]
        member _.``Overselling scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type BrokersFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Brokers.Features.Brokers.feature"

        [<Theory; MemberData(nameof BrokersFeature.Scenarios)>]
        member _.``Brokers list scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type BrokerDetailFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Brokers.Features.BrokerDetail.feature"

        [<Theory; MemberData(nameof BrokerDetailFeature.Scenarios)>]
        member _.``Broker detail scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type BrokerScopingFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Brokers.Features.BrokerScoping.feature"

        [<Theory; MemberData(nameof BrokerScopingFeature.Scenarios)>]
        member _.``Broker scoping scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type ManualEntryFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Transactions.Features.ManualEntry.feature"

        [<Theory; MemberData(nameof ManualEntryFeature.Scenarios)>]
        member _.``Manual entry scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type FormContractFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Web.Features.FormContract.feature"

        [<Theory; MemberData(nameof FormContractFeature.Scenarios)>]
        member _.``Form contract scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario

    type HomeFeature() =
        static member Scenarios: seq<obj[]> =
            theories "SavingsTracker.Tests.Web.Features.Home.feature"

        [<Theory; MemberData(nameof HomeFeature.Scenarios)>]
        member _.``Home page scenarios``(scenario: TickSpec.Xunit.XunitSerializableScenario) =
            source.RunScenario scenario
