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
    When I open the page of the user "Saver"
    Then the row "Current Mixed Savings" shows "Savings" under "Kind"
    And the row "Current Mixed Current" shows "Current" under "Kind"

  Scenario: Cash above the 32-bit minor unit range is stored exactly
    Given a current account named "Current Large Account"
    When I set the cash of "Current Large Account" to 30000000.00
    Then the web account "Current Large Account" has cash 30000000.00

  Scenario: A created current account answers 200
    When I create a current account named "Current Answered"
    Then the response status is 200

  Scenario: A blank account name is refused as invalid input
    When I create a current account named " " for the user "Anna"
    Then the response status is 400
    And the page reports "account name is blank"

  Scenario: A blank user is refused as invalid input
    When I create a current account named "Current Userless" for the user " "
    Then the response status is 400
    And the page reports "user is blank"

  Scenario: Only the user is reported when both names are blank
    When I create a current account named "" for the user ""
    Then the response status is 400
    And the page reports "user is blank"
    And the page does not report "account name is blank"

  Scenario: An unsupported currency is refused as invalid input
    When I create a current account in the currency "NOK" named "Current Currency Refused"
    Then the response status is 400
    And the page reports "unsupported currency: NOK"

  Scenario: Another spelling of an account that exists is a conflict
    Given a current account named "Anna / Current Spelled"
    When I create a current account named "anna / CURRENT  spelled"
    Then the response status is 409
    And the page reports "That user already has an account with that name."

  Scenario: Another user can have an account with the same name
    Given a current account named "Anna / Current Shared"
    When I create a current account named "Erik / Current Shared"
    Then the response status is 200
    And the page is titled "Erik – Current Shared"

  Scenario: Creating an account that exists is a conflict
    Given a current account named "Current Twice"
    When I create a current account named "Current Twice"
    Then the response status is 409
    And the page reports "That user already has an account with that name."

  Scenario: An account whose message cannot be stored is a failed save
    # Own database: its broken storage would fail the saves of other tests.
    Given a database of its own
    And no CurrentAccountCreated message can be stored
    When I create a current account named "Current Unsent"
    Then the response status is 500
    And the page reports "The account could not be created."
    And the application logged the error "The message CurrentAccountCreated could not be stored:"
    And the account "Current Unsent" is not stored

  Scenario: An account the database cannot write is a failed save and the app stays usable
    # Own database: its broken storage would fail the saves of other tests.
    Given a database of its own
    And the database cannot write current accounts
    When I create a current account named "Current Unwritten"
    Then the response status is 500
    And the page reports "The account could not be created."
    And the application logged the error "broken_disk"
    And the account "Current Unwritten" is not stored
    When the database works again
    And I create a current account named "Current Unwritten"
    Then the response status is 200
    And the page reports "Current Unwritten"

  Scenario: Setting the cash answers 200
    Given a current account named "Current Answered Cash"
    When I set the cash of "Current Answered Cash" to 10.00
    Then the response status is 200

  Scenario: Cash that is not a number is invalid input and changes nothing
    Given a current account named "Current Text Cash"
    And I set the cash of "Current Text Cash" to 5.00
    When I set the cash of "Current Text Cash" to the text "lots"
    Then the response status is 400
    And the page reports "Enter an amount."
    And the web account "Current Text Cash" has cash 5.00

  Scenario: Setting the cash from an out-of-date page is a conflict and changes nothing
    Given a current account named "Current Stale Page"
    And the page of "Current Stale Page" is left open
    And I set the cash of "Current Stale Page" to 5.00
    When I set the cash of "Current Stale Page" to 9.00 on the page left open
    Then the response status is 409
    And the page reports "The account changed while saving; try again."
    And the web account "Current Stale Page" has cash 5.00
    When I set the cash of "Current Stale Page" to 9.00 on the page that came back
    Then the response status is 200
    And the web account "Current Stale Page" has cash 9.00

  Scenario: Setting the cash without a version is invalid input and changes nothing
    Given a current account named "Current No Version"
    When I set the cash of "Current No Version" to 9.00 without a version
    Then the response status is 400
    And the page reports "The form has no valid account version; try again."
    And the web account "Current No Version" has cash 0.00

  Scenario Outline: Setting the cash with an invalid version is invalid input and changes nothing
    Given a current account named "Current Invalid Version"
    When I set the cash of "Current Invalid Version" to 9.00 with the version "<version>"
    Then the response status is 400
    And the page reports "The form has no valid account version; try again."
    And the web account "Current Invalid Version" has cash 0.00

    Examples:
      | version     |
      | lots        |
      | -1          |
      | 1.0         |
      | 99999999999 |

  Scenario: Setting the cash of an account that was never created is not found
    When I set the cash of "Current Missing Cash" to 10.00
    Then the response status is 404

  Scenario: Cash whose message cannot be stored is a failed save and keeps the old cash
    # Own database: its broken storage would fail the saves of other tests.
    Given a database of its own
    And a current account named "Current Cash Unsent"
    And I set the cash of "Current Cash Unsent" to 5.00
    And no CashUpdate message can be stored
    When I set the cash of "Current Cash Unsent" to 9.00
    Then the response status is 500
    And the page reports "The cash could not be saved."
    And the application logged the error "The message CashUpdate could not be stored:"
    And the web account "Current Cash Unsent" has cash 5.00

  Scenario: Cash the database cannot write is a failed save and the app stays usable
    # Own database: its broken storage would fail the saves of other tests.
    Given a database of its own
    And a current account named "Current Cash Unwritten"
    And I set the cash of "Current Cash Unwritten" to 5.00
    And the database cannot write cash
    When I set the cash of "Current Cash Unwritten" to 9.00
    Then the response status is 500
    And the page reports "The cash could not be saved."
    And the application logged the error "broken_disk"
    And the web account "Current Cash Unwritten" has cash 5.00
    When the database works again
    And I set the cash of "Current Cash Unwritten" to 9.00
    Then the response status is 200
    And the web account "Current Cash Unwritten" has cash 9.00

  Scenario: Setting the cash of a foreign currency account works before any rate refresh
    # Own database: the default rates apply only while no test has refreshed them.
    Given a database of its own
    When I create a current account in the currency "USD" named "Dollar Default Rates"
    And I set the cash of "Dollar Default Rates" to 10.00
    Then the response status is 200
    And the page reports "10.00 USD"
