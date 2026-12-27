Feature: Manual transaction entry
  Every transaction kind can be recorded from an account's page, without JavaScript.

  Scenario: A deposit is stored through the form
    Given a web account named "Manual Deposit Account"
    When I add a transaction to "Manual Deposit Account"
      | kind    | date       | amount |
      | Deposit | 2025-09-01 | 750.50 |
    Then the response status is 200
    And the page reports "Transaction added."
    And the web account "Manual Deposit Account" has cash 750.50

  Scenario: An invalid ISIN is a field error and stores nothing
    When I add a transaction to "Manual Invalid Isin Account"
      | kind | isin      | date       | quantity | price | amount |
      | Buy  | IE00B77D4 | 2025-09-01 | 5        | 10.00 | 50.00  |
    Then the response status is 400
    And the page reports "ISIN must be 12 characters"
    And the web account "Manual Invalid Isin Account" has cash 0.00

  Scenario: A deposit is stored through the form
    Given a web account named "Manual Kinds Account"
    When I add a transaction to "Manual Kinds Account"
      | kind    | date       | amount |
      | Deposit | 2025-09-01 | 100.00 |
    Then the page reports "Transaction added."
    When I open the transactions page for "Manual Kinds Account"
    Then the page reports "Deposit"

  Scenario: A buy is stored through the form
    When I add a transaction to "Manual Buy Account"
      | kind | isin         | date       | quantity | price | amount |
      | Buy  | IE00B77D4428 | 2025-09-01 | 5        | 10.00 | 50.00  |
    Then the page reports "Transaction added."
    When I open the transactions page for "Manual Buy Account"
    Then the page reports "Buy"

  Scenario: A sell is stored through the form
    Given a web account named "Manual Sell Account"
    And the web account has a buy of ISIN IE00B77D4428 on 2025-09-01 for cost 50.00
    When I add a transaction to "Manual Sell Account"
      | kind | isin         | date       | quantity | price | amount |
      | Sell | IE00B77D4428 | 2025-09-02 | 1        | 12.00 | 12.00  |
    Then the page reports "Transaction added."
    When I open the transactions page for "Manual Sell Account"
    Then the page reports "Sell"

  Scenario: A dividend is stored through the form
    When I add a transaction to "Manual Dividend Account"
      | kind     | isin         | date       | quantity | amount |
      | Dividend | IE00B77D4428 | 2025-09-01 | 5        | 12.00  |
    Then the page reports "Transaction added."
    When I open the transactions page for "Manual Dividend Account"
    Then the page reports "Dividend"

  Scenario: A lending interest is stored through the form
    When I add a transaction to "Manual Lending Account"
      | kind            | date       | amount |
      | LendingInterest | 2025-09-01 | 1.00   |
    Then the page reports "Transaction added."
    When I open the transactions page for "Manual Lending Account"
    Then the page reports "Lending interest"

  Scenario: An interest payment is stored through the form
    When I add a transaction to "Manual Interest Account"
      | kind            | date       | amount |
      | InterestPayment | 2025-09-01 | 2.00   |
    Then the page reports "Transaction added."
    When I open the transactions page for "Manual Interest Account"
    Then the page reports "Interest payment"

  Scenario: A capital gains tax is stored through the form
    When I add a transaction to "Manual Tax Account"
      | kind            | date       | amount |
      | CapitalGainsTax | 2025-09-01 | 3.00   |
    Then the page reports "Transaction added."
    When I open the transactions page for "Manual Tax Account"
    Then the page reports "Capital gains tax"

  Scenario: The amount feeds the field its kind uses
    When I add a transaction to "Manual Amount Account"
      | kind | isin         | date       | quantity | price  | amount |
      | Buy  | IE00B77D4428 | 2025-09-01 | 2        | 999.00 | 40.00  |
    Then the page reports "Transaction added."
    And the web account "Manual Amount Account" has cash -40.00

  Scenario: Adding the same deposit twice shows the duplicate message
    When I add a transaction to "Manual Duplicate Account"
      | kind    | date       | amount |
      | Deposit | 2025-09-01 | 100.00 |
    And I add a transaction to "Manual Duplicate Account"
      | kind    | date       | amount |
      | Deposit | 2025-09-01 | 100.00 |
    Then the response status is 409
    And the page reports "This transaction already exists."
    When I open the transactions page for "Manual Duplicate Account"
    Then the page reports "Version 2"

  Scenario: A currency the account does not hold is refused
    When I add a transaction to "Manual Currency Account"
      | kind    | date       | amount | currency |
      | Deposit | 2025-09-01 | 100.00 | SEK      |
    And I add a transaction to "Manual Currency Account"
      | kind    | date       | amount | currency |
      | Deposit | 2025-09-02 | 100.00 | USD      |
    Then the response status is 409
    And the page reports "This account holds a different currency."

  Scenario: A first transaction in another currency than the account is refused and writes nothing
    Given a web account named "Manual Euro Account"
    When I add a transaction to "Manual Euro Account"
      | kind    | date       | amount | currency |
      | Deposit | 2025-09-01 | 100.00 | EUR      |
    Then the response status is 409
    And the page reports "This account holds a different currency."
    And the web account "Manual Euro Account" has no transactions

  Scenario: A deposit form shows only the fields a deposit uses
    Given a web account named "Manual Deposit Fields Account"
    When I post an invalid manual transaction to "Manual Deposit Fields Account"
      | kind    | date       | amount |
      | Deposit | 2025-09-31 | 100.00 |
    Then the form selects the kind "Deposit"
    And the visible form fields are "date, amount, currency"
    And the hidden form fields are "isin, quantity, price, fee, tax, adrFee"

  Scenario: A buy form shows the fields a buy uses
    When I post an invalid manual transaction to "Manual Buy Fields Account"
      | kind | isin      | date       | quantity | price | amount |
      | Buy  | IE00B77D4 | 2025-09-01 | 5        | 10.00 | 50.00  |
    Then the form selects the kind "Buy"
    And the visible form fields are "isin, date, quantity, price, amount, fee, currency"
    And the hidden form fields are "tax, adrFee"

  Scenario: A buy of a security not stored yet stores the security and the transaction
    # Own database: other tests store securities, and this scenario needs them not stored yet.
    Given a database of its own
    When I add a transaction to "Manual Resolve Account"
      | kind | isin         | date       | quantity | price | amount |
      | Buy  | US0378331005 | 2025-09-01 | 5        | 10.00 | 50.00  |
    Then the page reports "Transaction added."
    And the web application has stored the security US0378331005
    And the web account "Manual Resolve Account" has cash -50.00

  Scenario: A security that cannot be resolved keeps the input and writes nothing
    Given the security US88160R1014 cannot be found
    When I add a transaction to "Manual Unresolved Account"
      | kind | isin         | date       | quantity | price | amount | fee  |
      | Buy  | US88160R1014 | 2025-09-01 | 5        | 10.00 | 50.00  | 1.50 |
    Then the response status is 400
    And the page reports "The security US88160R1014 could not be resolved: no listing was found for it."
    And the form selects the kind "Buy"
    And the form keeps the isin "US88160R1014"
    And the form keeps the date "2025-09-01"
    And the form keeps the quantity "5"
    And the form keeps the price "10.00"
    And the form keeps the amount "50.00"
    And the form keeps the fee "1.50"
    And the web account "Manual Unresolved Account" has no transactions
    And the web application has not stored the security US88160R1014

  Scenario: A buy of a security priced in another currency is stored before any rate refresh
    # Own database: the security gets another currency than other tests expect.
    Given a database of its own
    And the security US0378331005 is quoted in USD
    When I add a transaction to "Manual Default Rates Account"
      | kind | isin         | date       | quantity | price | amount |
      | Buy  | US0378331005 | 2025-09-01 | 5        | 10.00 | 50.00  |
    Then the response status is 200
    And the page reports "Transaction added."
    And the web account "Manual Default Rates Account" has cash -50.00

  Scenario: A form posted without its fields is invalid input
    Given a web account named "Manual Incomplete Account"
    When I post a manual transaction without its fields to "Manual Incomplete Account"
    Then the response status is 400
    And the web account "Manual Incomplete Account" has no transactions

  Scenario: A sell of more shares than the account holds is a conflict
    Given a web account named "Manual Oversell Account"
    And the web account has a buy of ISIN IE00B77D4428 on 2025-09-01 for cost 50.00
    When I add a transaction to "Manual Oversell Account"
      | kind | isin         | date       | quantity | price | amount |
      | Sell | IE00B77D4428 | 2025-09-02 | 5        | 12.00 | 60.00  |
    Then the response status is 409
    And the page reports "The sell of IE00B77D4428 takes 4 more shares than the account holds (1)."
    And the form keeps the quantity "5"

  Scenario: A failing listing service is a failed save and writes nothing
    Given the securities services answer 503
    When I add a transaction to "Manual Unreachable Account"
      | kind | isin         | date       | quantity | price | amount |
      | Buy  | US88160R1014 | 2025-09-01 | 5        | 10.00 | 50.00  |
    Then the response status is 500
    And the page reports "The security US88160R1014 could not be resolved: the service answered 503."
    And the web account "Manual Unreachable Account" has no transactions

  Scenario: A transaction whose message cannot be stored is a failed save and writes nothing
    # Own database: its broken storage would fail the saves of other tests.
    Given a database of its own
    And a web account named "Manual Unsent Account"
    And no TransactionsWritten message can be stored
    When I add a transaction to "Manual Unsent Account"
      | kind    | date       | amount |
      | Deposit | 2025-09-01 | 100.00 |
    Then the response status is 500
    And the page reports "The transaction could not be saved."
    And the application logged the error "The message TransactionsWritten could not be stored:"
    And the form keeps the amount "100.00"
    And the web account "Manual Unsent Account" has no transactions

  Scenario: A transaction the database cannot write is a failed save and leaves the app usable
    # Own database: its broken storage would fail the saves of other tests.
    Given a database of its own
    And a web account named "Manual Unwritten Account"
    And the database cannot write transactions
    When I add a transaction to "Manual Unwritten Account"
      | kind    | date       | amount |
      | Deposit | 2025-09-01 | 100.00 |
    Then the response status is 500
    And the page reports "The transaction could not be saved."
    And the application logged the error "broken_disk"
    And the web account "Manual Unwritten Account" has no transactions
    When the database works again
    And I add a transaction to "Manual Unwritten Account"
      | kind    | date       | amount |
      | Deposit | 2025-09-01 | 100.00 |
    Then the response status is 200
    And the web account "Manual Unwritten Account" has cash 100.00
