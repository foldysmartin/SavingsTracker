Feature: Accounts list
  The home page lists every account that has activity.

  Scenario: No account has activity
    When I open the accounts list
    Then the page reports "No accounts yet."
    And the page reports "Create one to get started."

  Scenario: An account is listed with its cash and security count
    Given a web account named "Northwind Trading"
    And the web account has a deposit of 1000.00 on 2025-09-01
    And the web account has a buy of ISIN IE00B77D4428 on 2025-09-02 for cost 100.00
    When I open the accounts list
    Then the page reports "Northwind Trading"
    And the page reports "900.00 SEK"
    And the row for "Northwind Trading" shows 1 securities
