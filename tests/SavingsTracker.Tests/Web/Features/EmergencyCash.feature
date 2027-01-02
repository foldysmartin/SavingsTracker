Feature: Emergency cash on the user page
  A user's page has a form for their emergency cash, and shows their allocation without it.

  Scenario: A user who saved nothing sees their full allocation below an empty amount
    Given a current account named "Anna / Wallet"
    And I set the cash of "Anna / Wallet" to 3000.00
    When I open the page of the user "Anna"
    Then the emergency cash field shows "0.00"
    And the row "Cash" shows "3,000.00" under "Value"
    And the page shows the emergency cash form, the allocation and the accounts in that order

  Scenario: Saving an amount leaves it out of the cash, the total and every share
    # Own database: the security gets another price and category than other tests expect.
    Given a database of its own
    And the quote for US0378331005 changes to 1000.00
    And a web account named "Anna / Reserve"
    And the web account has a deposit of 3100.00 on 2025-09-01
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 100.00
    And the web security US0378331005 is categorised as Stocks
    When I open the page of the user "Anna"
    Then the row "Stocks" shows "25.0 %" under "Share"
    And the row "Cash" shows "75.0 %" under "Share"
    And the row "Total" shows "4,000.00" under "Value"
    When I save "1000" as the emergency cash of "Anna"
    Then the response status is 200
    And the page is titled "Anna"
    And the page reports "Emergency cash updated."
    And the emergency cash field shows "1000.00"
    And the row "Stocks" shows "1,000.00" under "Value"
    And the row "Stocks" shows "33.3 %" under "Share"
    And the row "Cash" shows "2,000.00" under "Value"
    And the row "Cash" shows "66.7 %" under "Share"
    And the row "Total" shows "3,000.00" under "Value"
    And the row "Total" shows "100.0 %" under "Share"
    And the page shows the emergency cash form, the allocation and the accounts in that order

  Scenario: The saved amount is there when the page is opened again
    Given a current account named "Anna / Wallet"
    And I set the cash of "Anna / Wallet" to 3000.00
    When I save "1000.50" as the emergency cash of "Anna"
    And I open the page of the user "Anna"
    Then the emergency cash field shows "1000.50"
    And the row "Cash" shows "1,999.50" under "Value"
    And the page does not report "Emergency cash updated."

  Scenario: The filled-in amount can be submitted again
    Given a current account named "Anna / Wallet"
    When I save "1234567.50" as the emergency cash of "Anna"
    Then the emergency cash field shows "1234567.50"
    When I submit the emergency cash form as it came back
    Then the response status is 200
    And the page reports "Emergency cash updated."
    And the emergency cash field shows "1234567.50"

  Scenario: A later amount replaces the earlier one, and zero removes it
    Given a current account named "Anna / Wallet"
    When I save "1000" as the emergency cash of "Anna"
    And I save "250,75" as the emergency cash of "Anna"
    Then the emergency cash field shows "250.75"
    When I save "0" as the emergency cash of "Anna"
    Then the response status is 200
    And the emergency cash field shows "0.00"

  Scenario Outline: An amount that cannot be used is refused and keeps what was typed
    Given a current account named "Anna / Wallet"
    And I set the cash of "Anna / Wallet" to 3000.00
    When I save "1000" as the emergency cash of "Anna"
    And I open the page of the user "Anna"
    Then the row "Cash" shows "2,000.00" under "Value"
    When I save "<amount>" as the emergency cash of "Anna"
    Then the response status is 400
    And the page reports "<message>"
    And the emergency cash field shows "<amount>"
    And the row "Cash" shows "2,000.00" under "Value"
    When I open the page of the user "Anna"
    Then the emergency cash field shows "1000.00"

    Examples:
      | amount               | message                                                                       |
      |                      | Enter an amount.                                                              |
      | plenty               | The amount is not valid: not a number: plenty                                 |
      | 1,000.00             | The amount is not valid: not a number: 1,000.00                               |
      | 10.005               | The amount is not valid: more than 2 decimal places: 10.005                   |
      | 99999999999999999999 | The amount is not valid: amount is too large: 99999999999999999999            |
      | -0.01                | Emergency cash cannot be less than zero.                                      |

  Scenario: A form without an amount is refused
    Given a current account named "Anna / Wallet"
    When I save no emergency cash for "Anna"
    Then the response status is 400
    And the page reports "Enter an amount."

  Scenario: The typed amount comes back encoded
    Given a current account named "Anna / Wallet"
    When I save ""><b>1000</b>" as the emergency cash of "Anna"
    Then the response status is 400
    And the emergency cash field shows ""><b>1000</b>"
    And the page holds the text ""><b>1000</b>" only encoded

  Scenario Outline: A user without accounts has no emergency cash to set
    Given a current account named "Anna / Wallet"
    When I save "1000" as the emergency cash of "<user>"
    Then the response is 404

    Examples:
      | user |
      | Erik |
      |      |

  Scenario: Nothing is stored for a user without accounts
    When I save "1000" as the emergency cash of "Erik"
    Then the response is 404
    When I create a current account named "Erik / Wallet"
    And I open the page of the user "Erik"
    Then the emergency cash field shows "0.00"

  Scenario: A form without a token is refused
    Given a current account named "Anna / Wallet"
    When I save "1000" as the emergency cash of "Anna" without a token
    Then the response is 403
    When I open the page of the user "Anna"
    Then the emergency cash field shows "0.00"

  Scenario: An amount the database cannot write is a failed save and leaves the earlier one
    # Own database: its broken storage would fail the saves of other tests.
    Given a database of its own
    And a current account named "Anna / Wallet"
    And I set the cash of "Anna / Wallet" to 3000.00
    When I save "1000" as the emergency cash of "Anna"
    And I open the page of the user "Anna"
    Then the row "Cash" shows "2,000.00" under "Value"
    Given the database cannot write emergency cash
    When I save "1500,5" as the emergency cash of "Anna"
    Then the response status is 500
    And the page reports "The emergency cash could not be saved."
    And the emergency cash field shows "1500,5"
    And the row "Cash" shows "2,000.00" under "Value"
    And the application logged the error "Setting the emergency cash of Anna"
    When the database works again
    And I open the page of the user "Anna"
    Then the emergency cash field shows "1000.00"

  Scenario: An account can be named like the form's address
    Given a current account named "Anna / Emergency-cash"
    When I open the account page for "Anna / Emergency-cash"
    Then the response status is 200
    And the page is titled "Anna – Emergency-cash"
    When I save "1000" as the emergency cash of "Anna"
    Then the response status is 200
    And the page is titled "Anna"
