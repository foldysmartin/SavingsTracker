Feature: Broker overview
  Each broker's page shows its own position and links to its transaction log.

  Scenario: An unknown broker renders an empty overview
    When I open the broker page for "Ghost Broker"
    Then the page reports "Ghost Broker"
    And the page reports "0.00 SEK"
    And the page reports "No securities yet."

  Scenario: A known broker shows its position and its tabs
    Given a web broker named "Northwind Trading"
    And the web broker has a deposit of 500.00 on 2025-09-01
    When I open the broker page for "Northwind Trading"
    Then the page reports "500.00 SEK"
    And the page reports "Overview"
    And the page reports "Transactions"

  Scenario: An unparseable broker name is a missing page
    When I open the broker page for ""
    Then the response is 404

  Scenario: The log lists the broker's transactions
    Given a web broker named "Log Broker"
    And the web broker has a deposit of 500.00 on 2025-09-01
    And the web broker has a buy of ISIN IE00B77D4428 on 2025-09-02 for cost 100.00
    When I open the transactions page for "Log Broker"
    Then the page reports "Version 2"
    And the page reports "2025-09-01"
    And the page reports "Deposit"
    And the page reports "IE00B77D4428"
    And the page reports "Buy"

  Scenario: The log of an unknown broker is empty
    When I open the transactions page for "Ghost Log Broker"
    Then the page reports "No transactions yet."
