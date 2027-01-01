Feature: User page
  Each user has a page with their allocation and their accounts, and no one else's.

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

  Scenario: Each page shows only its own user's allocation, above the accounts
    Given a savings account named "Anna / Avanza"
    And the web account has a deposit of 400.00 on 2025-09-01
    And the web account has a buy of ISIN IE00B77D4428 on 2025-09-02 for cost 100.00
    And a savings account named "Erik / Avanza"
    And the web account has a deposit of 150.00 on 2025-09-01
    And the web account has a buy of ISIN IE00B77D4428 on 2025-09-02 for cost 125.00
    When I open the page of the user "Anna"
    Then the allocation lists the rows Stocks, Bonds, Gold, CTA, Cash, Uncategorised, Total
    And the row "Cash" shows "300.00" under "Value"
    And the row "Cash" shows "75.0 %" under "Share"
    And the row "Uncategorised" shows "100.00" under "Value"
    And the row "Uncategorised" shows "25.0 %" under "Share"
    And the row "Total" shows "400.00" under "Value"
    And the allocation comes before the accounts
    When I open the page of the user "Erik"
    Then the row "Cash" shows "25.00" under "Value"
    And the row "Cash" shows "20.0 %" under "Share"
    And the row "Uncategorised" shows "100.00" under "Value"
    And the row "Uncategorised" shows "80.0 %" under "Share"
    And the row "Total" shows "125.00" under "Value"

  Scenario: A user without money sees the five categories at zero and the total
    Given a savings account named "Unfunded"
    When I open the page of the user "Saver"
    Then the page reports "Allocation (SEK)"
    And the allocation lists the rows Stocks, Bonds, Gold, CTA, Cash, Total
    And the row "Stocks" shows "0.00" under "Value"
    And the row "Stocks" shows "0.0 %" under "Share"
    And the row "Cash" shows "0.00" under "Value"
    And the row "Total" shows "0.00" under "Value"
    And the row "Total" shows "0.0 %" under "Share"

  Scenario: Values and shares show in category order
    # Own database: the security gets another price than other tests expect.
    Given a database of its own
    And the quote for US0378331005 changes to 250.00
    And a web account named "Allocated"
    And the web account has a deposit of 100.00 on 2025-09-01
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 30.00
    And the web security US0378331005 is categorised as Stocks
    When I open the page of the user "Saver"
    Then the allocation lists the rows Stocks, Bonds, Gold, CTA, Cash, Total
    And the row "Stocks" shows "250.00" under "Value"
    And the row "Stocks" shows "78.1 %" under "Share"
    And the row "Bonds" shows "0.00" under "Value"
    And the row "Cash" shows "70.00" under "Value"
    And the row "Cash" shows "21.9 %" under "Share"
    And the row "Total" shows "320.00" under "Value"
    And the row "Total" shows "100.0 %" under "Share"

  Scenario: An uncategorised holding shows its row before the total
    # Own database: the security gets another price than other tests expect.
    Given a database of its own
    And the quote for US0378331005 changes to 250.00
    And a web account named "Allocation Uncategorised"
    And the web account has a deposit of 100.00 on 2025-09-01
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 30.00
    When I open the page of the user "Saver"
    Then the allocation lists the rows Stocks, Bonds, Gold, CTA, Cash, Uncategorised, Total
    And the row "Uncategorised" shows "250.00" under "Value"
    And the row "Uncategorised" shows "78.1 %" under "Share"
    And the row "Stocks" shows "0.00" under "Value"

  Scenario: Categorising a security on the securities page moves its value on the user page
    # Own database: the security gets another price than other tests expect.
    Given a database of its own
    And the quote for US0378331005 changes to 250.00
    And a web account named "Allocation Moves"
    And the web account has a deposit of 100.00 on 2025-09-01
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 30.00
    When I save the category Gold for the security US0378331005
    And I open the page of the user "Saver"
    Then the allocation lists the rows Stocks, Bonds, Gold, CTA, Cash, Total
    And the row "Gold" shows "250.00" under "Value"
    And the row "Gold" shows "78.1 %" under "Share"

  Scenario: Accounts in several currencies still show the allocation in SEK
    # Own database: exchange rates revalue the accounts of every test.
    Given a database of its own
    And the web rates have been refreshed
    And a web account named "Krona Cash"
    And the web account has a deposit of 100.00 on 2025-09-01
    When I create a current account in the currency "USD" named "Dollar Cash"
    And I set the cash of "Dollar Cash" to 10.00
    And I open the page of the user "Saver"
    Then the allocation lists the rows Stocks, Bonds, Gold, CTA, Cash, Total
    And the Cash value of the allocation is more than 100.00
