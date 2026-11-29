Feature: Savings accounts are created explicitly
  An account exists only once it has been created, and nothing else creates it.

  Scenario: A created account is listed with no cash and no securities
    Given a savings account named "Savings Created"
    When I open the accounts list
    Then the page reports "Savings Created"
    And the page reports "0.00 SEK"
    And the row for "Savings Created" shows 0 securities

  Scenario: Importing into an uncreated account is a missing page
    When I post the CSV file to "Savings Ghost Import"
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Insättning;;;1000;SEK;;
      """
    Then the response is 404

  Scenario: Manual entry into an uncreated account is a missing page
    When I add a transaction to the uncreated account "Savings Ghost Manual"
      | kind    | date       | amount |
      | Deposit | 2025-09-01 | 100.00 |
    Then the response is 404

  Scenario: Applying a transaction to an account with no creation row is refused
    Given an account that was never created
    When I apply a deposit to it
    Then apply reports an unknown account
