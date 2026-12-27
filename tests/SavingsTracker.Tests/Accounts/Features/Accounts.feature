Feature: Accounts list
  The home page lists every account that has activity.

  Scenario: No account has activity
    # Own database: the shared one holds the accounts of other tests.
    Given a database of its own
    When I open the accounts list
    Then the page reports "No accounts yet."
    And the page reports "Create one to get started."

  Scenario: An account is listed with its cash and security count
    Given a web account named "Northwind Trading"
    And the web account has a deposit of 1000.00 on 2025-09-01
    And the web account has a buy of ISIN IE00B77D4428 on 2025-09-02 for cost 100.00
    When I open the accounts list
    Then the row "Northwind Trading" shows "900.00 SEK" under "Cash"
    And the row for "Northwind Trading" shows 1 securities

  Scenario: A savings account is listed with its total value
    # Own database: exchange rates revalue the accounts of every test.
    Given a database of its own
    And the web rates have been refreshed
    And the security US0378331005 is quoted in USD
    And a web account named "Total Holder"
    And the web account has a deposit of 1000.00 on 2025-09-01
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 50.00
    And the web account has a buy of ISIN IE00B77D4428 on 2025-09-03 for cost 50.00
    When I open the accounts list
    Then the row "Total Holder" shows "900.00 SEK" under "Cash"
    And the row "Total Holder" shows "2,059.91 SEK" under "Total value"

  Scenario: A current account has no total value
    Given a current account named "Everyday"
    When I open the accounts list
    Then the row "Everyday" shows "—" under "Total value"
