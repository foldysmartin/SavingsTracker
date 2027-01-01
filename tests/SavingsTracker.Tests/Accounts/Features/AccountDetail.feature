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

  Scenario: An import before any rate refresh is valued at the default rates
    # Own database: the security gets another currency than other tests expect.
    Given a database of its own
    And a web account named "Default Rates Import"
    And the security US0378331005 is quoted in USD
    When I import the CSV into "Default Rates Import"
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;10;10,00;-100,00;SEK;;US0378331005
      """
    Then the response status is 200
    And the page reports "Imported 1 transactions."
    And the row "US0378331005" shows "1,000.00 USD" under "Value (local)"
    And the row "US0378331005" shows "10,000.00" under "Value"

  Scenario: The account page names each position and shows what it is worth
    Given a web account named "Valued Account"
    And the web account has a buy of ISIN IE00B77D4428 on 2025-09-02 for cost 50.00
    When I open the account page for "Valued Account"
    Then the row "IE00B77D4428" shows "IE00B77D4428 NAME" under "Name"
    And the row "IE00B77D4428" shows "100.00" under "Value"
    And the page does not report "Value (local)"

  Scenario: A position in another currency also shows its local value
    # Own database: exchange rates revalue the accounts of every test.
    Given a database of its own
    And the web rates have been refreshed
    And the security US0378331005 is quoted in USD
    And a web account named "Foreign Holder"
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 50.00
    And the web account has a buy of ISIN IE00B77D4428 on 2025-09-03 for cost 50.00
    When I open the account page for "Foreign Holder"
    Then the row "US0378331005" shows "1,059.91" under "Value"
    And the row "US0378331005" shows "100.00 USD" under "Value (local)"
    And the row "IE00B77D4428" shows "100.00" under "Value"
    And the row "IE00B77D4428" shows "" under "Value (local)"

  Scenario Outline: A name with special characters can be created, opened and followed to its transactions
    When I create a savings account named "<name>"
    Then the response status is 200
    And the page is titled "Saver – <name>"
    When I open "<name>" from the accounts list
    Then the response status is 200
    And the page is titled "Saver – <name>"
    When I follow the link "Transactions"
    Then the response status is 200
    And the page is titled "Saver – <name> transactions"
    When I open the account page for "<name>"
    Then the response status is 200
    And the page is titled "Saver – <name>"

    Examples:
      | name         |
      | Rainy Days   |
      | North/south  |
      | Spöket       |
