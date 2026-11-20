namespace SavingsTracker.Tests

open global.Xunit

module FeatureTests =
    let source =
        TickSpec.Xunit.AssemblyStepDefinitionsSource(System.Reflection.Assembly.GetExecutingAssembly())
