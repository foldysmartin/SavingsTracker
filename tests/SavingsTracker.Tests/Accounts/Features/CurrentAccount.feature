Feature: Current accounts
  A current account holds cash the user sets directly, and setting it again overwrites it.

  Scenario: A savings account still creates through its own route
    When I create a savings account named "Current Control Savings"
    Then the page reports "Current Control Savings"

  Scenario: A current account is created at zero
    When I create a current account named "Current Zero Account"
    Then the page reports "Current Zero Account"

  Scenario: Setting the cash shows the amount
    Given a current account named "Current Set Account"
    When I set the cash of "Current Set Account" to 750.75
    Then the page reports "750.75 SEK"

  Scenario: Setting the cash again overwrites it
    Given a current account named "Current Overwrite Account"
    And I set the cash of "Current Overwrite Account" to 750.75
    When I set the cash of "Current Overwrite Account" to 500.00
    Then the page reports "500.00 SEK"

  Scenario: Setting the cash of an account that was never created is a missing page
    When I set the cash of "Current Ghost Account" to 10.00
    Then the response is 404

  Scenario: Both kinds are listed together
    Given a savings account named "Current Mixed Savings"
    And a current account named "Current Mixed Current"
    When I open the accounts list
    Then the page reports "Current Mixed Savings"
    And the page reports "Current Mixed Current"

  Scenario: Cash above the 32-bit minor unit range is stored exactly
    Given a current account named "Current Large Account"
    When I set the cash of "Current Large Account" to 30000000.00
    Then the web account "Current Large Account" has cash 30000000.00
