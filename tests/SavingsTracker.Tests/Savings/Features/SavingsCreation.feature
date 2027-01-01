Feature: Savings accounts are created explicitly
  An account exists only once it has been created, and nothing else creates it.

  Scenario: A created account is listed with no cash and no securities
    Given a savings account named "Savings Created"
    When I open the accounts list
    Then the row "Savings Created" shows "0.00 SEK" under "Cash"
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

  Scenario: A blank name is refused as invalid input
    When I create a savings account named " "
    Then the response status is 400
    And the page reports "account name is blank"

  Scenario: An unsupported currency is refused as invalid input
    When I create a savings account in the currency "NOK" named "Savings Currency Refused"
    Then the response status is 400
    And the page reports "unsupported currency: NOK"
    And the account "Savings Currency Refused" is not stored

  Scenario: Creating an account that exists is a conflict
    Given a savings account named "Savings Twice"
    When I create a savings account named "Savings Twice"
    Then the response status is 409
    And the page reports "An account with that name already exists."

  Scenario: A created savings account answers 200
    When I create a savings account named "Savings Answered"
    Then the response status is 200

  Scenario: An account whose message cannot be stored is a failed save
    # Own database: its broken storage would fail the saves of other tests.
    Given a database of its own
    And no SavingsAccountCreated message can be stored
    When I create a savings account named "Savings Unsent"
    Then the response status is 500
    And the page reports "The account could not be created."
    And the application logged the error "The message SavingsAccountCreated could not be stored:"
    And the account "Savings Unsent" is not stored

  Scenario: An account the database cannot write is a failed save and the app stays usable
    # Own database: its broken storage would fail the saves of other tests.
    Given a database of its own
    And the database cannot write savings accounts
    When I create a savings account named "Savings Unwritten"
    Then the response status is 500
    And the page reports "The account could not be created."
    And the application logged the error "broken_disk"
    And the account "Savings Unwritten" is not stored
    When the database works again
    And I create a savings account named "Savings Unwritten"
    Then the response status is 200
    And the page reports "Savings Unwritten"
