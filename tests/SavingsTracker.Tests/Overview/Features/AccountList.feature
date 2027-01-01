Feature: Account list
  Every created account is listed with its kind, ordered by user and then by account name.

  Scenario: A created account is listed before it has any transaction
    Given an account named "Overview Empty Account"
    When I list the accounts
    Then the account list holds "Overview Empty Account"

  Scenario: One account appears after a deposit
    Given an account named "Overview One Account" with a deposit of 500.00 on 2025-09-01
    When I list the accounts
    Then the account list holds "Overview One Account"

  Scenario: The accounts of one user are ordered by name
    Given an account named "Overview Zebra" with a deposit of 100.00 on 2025-09-01
    And an account named "Overview Alpha" with a deposit of 200.00 on 2025-09-01
    When I list the accounts
    Then the account list holds "Overview Alpha" before "Overview Zebra"

  Scenario: Accounts are ordered by user before name
    Given an account named "Erik / Alpha"
    And an account named "Anna / Zebra"
    When I list the accounts
    Then the account list holds "Anna / Zebra" before "Erik / Alpha"

  Scenario: Each account reports its own cash and securities
    Given an account named "Overview Counted" with a deposit of 500.00 on 2025-09-01
    When I list the accounts
    Then the account "Overview Counted" has cash 500.00 and 0 securities

  Scenario: A savings account is listed as Savings
    Given an account named "Overview Kind Savings" with a deposit of 500.00 on 2025-09-01
    When I list the accounts
    Then the account "Overview Kind Savings" is a Savings account

  Scenario: A first buy makes cash negative and still lists it as Savings
    Given an account named "Overview Kind Negative" with a buy of 100.00 on 2025-09-01
    When I list the accounts
    Then the account "Overview Kind Negative" has cash -100.00 and 1 securities

  Scenario: An account that was never created is a missing page
    When I open the account page for "Overview Ghost Account"
    Then the response is 404

  Scenario: The log of an account that was never created is a missing page
    When I open the transactions page for "Overview Ghost Log"
    Then the response is 404
