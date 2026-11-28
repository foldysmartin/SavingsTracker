Feature: Manual transaction entry
  Every transaction kind can be recorded from a broker's page, without JavaScript.

  Scenario: A deposit is stored through the form
    Given a web broker named "Manual Deposit Broker"
    When I add a transaction to "Manual Deposit Broker"
      | kind    | date       | amount |
      | Deposit | 2025-09-01 | 750.50 |
    Then the page reports "Transaction added."
    And the web broker "Manual Deposit Broker" has cash 750.50

  Scenario: An invalid ISIN is a field error and stores nothing
    When I add a transaction to "Manual Invalid Isin Broker"
      | kind | isin      | date       | quantity | price | amount |
      | Buy  | IE00B77D4 | 2025-09-01 | 5        | 10.00 | 50.00  |
    Then the page reports "ISIN must be 12 characters"
    And the web broker "Manual Invalid Isin Broker" has cash 0.00

  Scenario: A deposit is stored through the form
    Given a web broker named "Manual Kinds Broker"
    When I add a transaction to "Manual Kinds Broker"
      | kind    | date       | amount |
      | Deposit | 2025-09-01 | 100.00 |
    Then the page reports "Transaction added."
    When I open the transactions page for "Manual Kinds Broker"
    Then the page reports "Deposit"

  Scenario: A buy is stored through the form
    When I add a transaction to "Manual Buy Broker"
      | kind | isin         | date       | quantity | price | amount |
      | Buy  | IE00B77D4428 | 2025-09-01 | 5        | 10.00 | 50.00  |
    Then the page reports "Transaction added."
    When I open the transactions page for "Manual Buy Broker"
    Then the page reports "Buy"

  Scenario: A sell is stored through the form
    Given a web broker named "Manual Sell Broker"
    And the web broker has a buy of ISIN IE00B77D4428 on 2025-09-01 for cost 50.00
    When I add a transaction to "Manual Sell Broker"
      | kind | isin         | date       | quantity | price | amount |
      | Sell | IE00B77D4428 | 2025-09-02 | 1        | 12.00 | 12.00  |
    Then the page reports "Transaction added."
    When I open the transactions page for "Manual Sell Broker"
    Then the page reports "Sell"

  Scenario: A dividend is stored through the form
    When I add a transaction to "Manual Dividend Broker"
      | kind     | isin         | date       | quantity | amount |
      | Dividend | IE00B77D4428 | 2025-09-01 | 5        | 12.00  |
    Then the page reports "Transaction added."
    When I open the transactions page for "Manual Dividend Broker"
    Then the page reports "Dividend"

  Scenario: A lending interest is stored through the form
    When I add a transaction to "Manual Lending Broker"
      | kind            | date       | amount |
      | LendingInterest | 2025-09-01 | 1.00   |
    Then the page reports "Transaction added."
    When I open the transactions page for "Manual Lending Broker"
    Then the page reports "Lending interest"

  Scenario: An interest payment is stored through the form
    When I add a transaction to "Manual Interest Broker"
      | kind            | date       | amount |
      | InterestPayment | 2025-09-01 | 2.00   |
    Then the page reports "Transaction added."
    When I open the transactions page for "Manual Interest Broker"
    Then the page reports "Interest payment"

  Scenario: A capital gains tax is stored through the form
    When I add a transaction to "Manual Tax Broker"
      | kind            | date       | amount |
      | CapitalGainsTax | 2025-09-01 | 3.00   |
    Then the page reports "Transaction added."
    When I open the transactions page for "Manual Tax Broker"
    Then the page reports "Capital gains tax"

  Scenario: The amount feeds the field its kind uses
    When I add a transaction to "Manual Amount Broker"
      | kind | isin         | date       | quantity | price  | amount |
      | Buy  | IE00B77D4428 | 2025-09-01 | 2        | 999.00 | 40.00  |
    Then the page reports "Transaction added."
    And the web broker "Manual Amount Broker" has cash -40.00

  Scenario: Adding the same deposit twice shows the duplicate message
    When I add a transaction to "Manual Duplicate Broker"
      | kind    | date       | amount |
      | Deposit | 2025-09-01 | 100.00 |
    And I add a transaction to "Manual Duplicate Broker"
      | kind    | date       | amount |
      | Deposit | 2025-09-01 | 100.00 |
    Then the page reports "This transaction already exists."
    When I open the transactions page for "Manual Duplicate Broker"
    Then the page reports "Version 1"

  Scenario: A currency the broker does not hold is refused
    When I add a transaction to "Manual Currency Broker"
      | kind    | date       | amount | currency |
      | Deposit | 2025-09-01 | 100.00 | SEK      |
    And I add a transaction to "Manual Currency Broker"
      | kind    | date       | amount | currency |
      | Deposit | 2025-09-02 | 100.00 | USD      |
    Then the page reports "This broker holds a different currency."
