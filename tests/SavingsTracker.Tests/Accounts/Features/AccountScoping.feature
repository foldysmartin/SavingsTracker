Feature: Import is scoped to one account
  An import writes only to the account whose page posted it, and an account exists only once a
  transaction has been stored.

  Scenario: Importing into a new account creates it
    When I import the CSV into "Scoped New Account"
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Insättning;;;1000;SEK;;
      """
    Then the page reports "Imported 1 transactions."
    When I open the accounts list
    Then the page reports "Scoped New Account"

  Scenario: The same CSV into two accounts stays independent
    When I import the CSV into "Scoped First Account"
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Insättning;;;1000;SEK;;
      """
    And I import the CSV into "Scoped Second Account"
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Insättning;;;1000;SEK;;
      """
    Then the web account "Scoped First Account" has cash 1000.00
    And the web account "Scoped Second Account" has cash 1000.00

  Scenario: Importing nothing into a new account does not create it
    When I import an empty file into "Scoped Ghost Account"
    Then the page reports "No transactions were imported, so the account was not created."
    When I open the accounts list
    Then the page does not report "Scoped Ghost Account"

  Scenario: Importing nothing into an existing account says so
    Given a web account named "Scoped Existing Account"
    And the web account has a deposit of 1000.00 on 2025-09-01
    When I import an empty file into "Scoped Existing Account"
    Then the page reports "No new transactions."
