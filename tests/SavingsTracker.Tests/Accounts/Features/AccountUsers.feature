Feature: Accounts of several users
  An account belongs to a user, and its name only has to be unique among the accounts of that user.

  Scenario: A deposit into one savings account leaves the other user's account of that name alone
    Given a savings account named "Anna / Avanza"
    And a savings account named "Erik / Avanza"
    When I add a transaction to "Anna / Avanza"
      | kind    | date       | amount  |
      | Deposit | 2025-09-01 | 1000.00 |
    Then the response status is 200
    And the web account "Anna / Avanza" has cash 1000.00
    And the web account "Anna / Avanza" has 1 stored transaction
    And the web account "Anna / Avanza" has the version 2
    And the web account "Erik / Avanza" has cash 0.00
    And the web account "Erik / Avanza" has no transactions
    And the web account "Erik / Avanza" has the version 1

  Scenario: One export can be imported for two users with the same account name
    Given a savings account named "Anna / Avanza"
    And a savings account named "Erik / Avanza"
    When I import the CSV into "Anna / Avanza"
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Insättning;;;1000;SEK;;
      2025-09-01;Köp;8;10,00;-80,00;SEK;;IE00B77D4428
      """
    Then the page reports "Imported 2 transactions."
    And the web account "Anna / Avanza" has cash 920.00
    And the web account "Erik / Avanza" has cash 0.00
    And the web account "Erik / Avanza" has the version 1
    When I import the CSV into "Erik / Avanza"
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Insättning;;;1000;SEK;;
      2025-09-01;Köp;5;10,00;-50,00;SEK;;IE00B77D4428
      """
    Then the page reports "Imported 2 transactions."
    And the web account "Erik / Avanza" has cash 950.00
    And the row "IE00B77D4428" shows "5" under "Owned"
    And the row "IE00B77D4428" shows "500.00" under "Value"
    And the web account "Anna / Avanza" has cash 920.00
    And the web account "Anna / Avanza" has the version 3
    When I open the account page for "Anna / Avanza"
    Then the row "IE00B77D4428" shows "8" under "Owned"
    And the row "IE00B77D4428" shows "800.00" under "Value"

  Scenario: Setting the cash of one current account leaves the other user's account of that name alone
    Given a current account named "Anna / Avanza"
    And a current account named "Erik / Avanza"
    When I set the cash of "Anna / Avanza" to 750.75
    Then the page reports "750.75 SEK"
    And the web account "Anna / Avanza" has the version 2
    And the stored cash of "Erik / Avanza" is 0.00
    And the web account "Erik / Avanza" has cash 0.00
    And the web account "Erik / Avanza" has the version 1
    When I set the cash of "Erik / Avanza" to 20.00
    Then the page reports "20.00 SEK"
    And the stored cash of "Anna / Avanza" is 750.75

  Scenario: Each user's account has a page and a row of its own
    When I create a savings account named "Anna / Avanza"
    And I create a current account named "Erik / Avanza"
    And I open "Anna / Avanza" from the accounts list
    Then the response status is 200
    And the page is titled "Anna – Avanza"
    And the page reports "No securities yet."
    When I open "Erik / Avanza" from the accounts list
    Then the response status is 200
    And the page is titled "Erik – Avanza"
    And the page reports "Set cash"

  Scenario: Another spelling of the names opens the same account
    Given a savings account named "Anna / Avanza"
    When I open the account page for "anna / AVANZA"
    Then the response status is 200
    And the page is titled "Anna – Avanza"

  Scenario Outline: An address that names no account is a missing page for every page and form
    Given a savings account named "Anna / Avanza"
    And a current account named "Anna / Wallet"
    When I open the home page
    Then every page and form below "<address>" is missing

    Examples:
      | address                |
      | /accounts/Erik/Avanza  |
      | /accounts/Anna/Unknown |
      | /accounts/%20/Avanza   |
      | /accounts/Anna/%20     |
      | /accounts/Avanza       |
      | /accounts/Wallet       |

  Scenario: An account can be called Transactions
    Given a savings account named "Anna / Transactions"
    When I open the account page for "Anna / Transactions"
    Then the page is titled "Anna – Transactions"
    When I follow the link "Transactions"
    Then the page is titled "Anna – Transactions transactions"
