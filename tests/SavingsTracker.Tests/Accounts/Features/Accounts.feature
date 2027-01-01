Feature: User page
  Each user has a page that lists their accounts and no one else's.

  Scenario: The page is named after the user and lists only that user's accounts
    Given a savings account named "Anna / Pension"
    And a current account named "Erik / Wallet"
    And a current account named "Anna / Avanza"
    When I open the page of the user "Anna"
    Then the response status is 200
    And the page is titled "Anna"
    And the page has the heading "Anna"
    And the page lists the accounts Avanza, Pension
    And the accounts have the columns Account, Kind, Cash, Securities, Total value
    When I open the page of the user "Erik"
    Then the page is titled "Erik"
    And the page lists the accounts Wallet

  Scenario: Another spelling of the name opens the same page
    Given a savings account named "Anna / Avanza"
    When I open the page of the user " ANNA "
    Then the response status is 200
    And the page is titled "Anna"
    And the page lists the accounts Avanza

  Scenario: A user without an account is a missing page
    Given a savings account named "Anna / Avanza"
    When I open the page of the user "Erik"
    Then the response is 404

  Scenario: A blank user is a missing page
    When I open the page of the user " "
    Then the response is 404

  Scenario Outline: A user name with special characters is linked from the home page
    Given a savings account named "<name> / Avanza"
    When I open the home page
    And I follow the link "<name>"
    Then the response status is 200
    And the page is titled "<name>"
    And the page lists the accounts Avanza

    Examples:
      | name        |
      | Anna Karin  |
      | North/south |
      | Åsa         |

  Scenario: The heading of an account's pages links to the page of its user
    Given a savings account named "Anna / Avanza"
    When I open the account page for "Anna / Avanza"
    Then the page has the heading "Anna – Avanza"
    When I follow the link "Anna"
    Then the page is titled "Anna"
    When I open the transactions page for "Anna / Avanza"
    Then the page has the heading "Anna – Avanza"
    When I follow the link "Anna"
    Then the page is titled "Anna"

  Scenario: An account is listed with its cash and security count
    Given a web account named "Northwind Trading"
    And the web account has a deposit of 1000.00 on 2025-09-01
    And the web account has a buy of ISIN IE00B77D4428 on 2025-09-02 for cost 100.00
    When I open the page of the user "Saver"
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
    When I open the page of the user "Saver"
    Then the row "Total Holder" shows "900.00 SEK" under "Cash"
    And the row "Total Holder" shows "2,059.91 SEK" under "Total value"

  Scenario: A current account has no total value
    Given a current account named "Everyday"
    When I open the page of the user "Saver"
    Then the row "Everyday" shows "—" under "Total value"
