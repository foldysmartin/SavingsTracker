namespace SavingsTracker.Tests

module Steps =
    let mutable result: bool option = None

    [<TickSpec.Given("the Temp library placeholder")>]
    let givenPlaceholder () = result <- None

    [<TickSpec.When("the placeholder is called")>]
    let whenCalled () = result <- Some (SavingsTracker.Temp.Temp.placeholder ())

    [<TickSpec.Then("the result is true")>]
    let thenResultIsTrue () = Xunit.Assert.Equal(Some true, result)
