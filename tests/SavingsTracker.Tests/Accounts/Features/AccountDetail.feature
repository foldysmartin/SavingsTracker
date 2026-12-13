Feature: Account overview
  Each account's page shows its own position and links to its transaction log.

  Scenario: An account that was never created is a missing page
    When I open the account page for "Ghost Account"
    Then the response is 404

  Scenario: A known account shows its position and its tabs
    Given a web account named "Northwind Trading"
    And the web account has a deposit of 500.00 on 2025-09-01
    When I open the account page for "Northwind Trading"
    Then the page reports "500.00 SEK"
    And the page reports "Overview"
    And the page reports "Transactions"

  Scenario: An unparseable account name is a missing page
    When I open the account page for ""
    Then the response is 404

  Scenario: The log lists the account's transactions
    Given a web account named "Log Account"
    And the web account has a deposit of 500.00 on 2025-09-01
    And the web account has a buy of ISIN IE00B77D4428 on 2025-09-02 for cost 100.00
    When I open the transactions page for "Log Account"
    Then the page reports "Version 3"
    And the page reports "2025-09-01"
    And the page reports "Deposit"
    And the page reports "IE00B77D4428"
    And the page reports "Buy"

  Scenario: The log of an account that was never created is a missing page
    When I open the transactions page for "Ghost Log Account"
    Then the response is 404

  Scenario: An import that needs exchange rates says to refresh them
    Given a web account named "No Rates Import"
    And the security US0378331005 is quoted in USD
    When I import the CSV into "No Rates Import"
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;10;10,00;-100,00;SEK;;US0378331005
      """
    Then the page reports "Refresh exchange rates before adding transactions in another currency."
    And the web account "No Rates Import" has no transactions
