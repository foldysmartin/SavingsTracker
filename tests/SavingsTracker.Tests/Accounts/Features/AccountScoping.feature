Feature: Import is scoped to one account
  An import writes only to the account whose page posted it, and it refuses an account that was
  never created.

  Scenario: Importing into a created account stores its rows
    Given a web account named "Scoped New Account"
    When I import the CSV into "Scoped New Account"
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Insättning;;;1000;SEK;;
      """
    Then the page reports "Imported 1 transactions."
    When I open the page of the user "Saver"
    Then the row "Scoped New Account" shows "1,000.00 SEK" under "Cash"

  Scenario: The same CSV into two accounts stays independent
    Given a web account named "Scoped First Account"
    And a web account named "Scoped Second Account"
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

  Scenario: Importing nothing into an uncreated account is a missing page
    When I post an empty file to "Scoped Ghost Account"
    Then the response is 404

  Scenario: Importing nothing into a created account says so
    Given a web account named "Scoped Existing Account"
    And the web account has a deposit of 1000.00 on 2025-09-01
    When I import an empty file into "Scoped Existing Account"
    Then the response status is 200
    And the page reports "No new transactions."

  Scenario: Posting no file is invalid input
    Given a web account named "Scoped No File Account"
    When I post no file to "Scoped No File Account"
    Then the response status is 400
    And the page reports "no file was uploaded"
