Feature: Account list
  Every account with activity is listed, in account id order. The list spans the whole database,
  so scenarios assert on the accounts they create rather than on the list's exact contents.

  Scenario: An account with no activity is not listed
    Given an account named "Overview Empty Account"
    When I list the accounts
    Then the account list does not hold "Overview Empty Account"

  Scenario: One account appears after a deposit
    Given an account named "Overview One Account" with a deposit of 500.00 on 2025-09-01
    When I list the accounts
    Then the account list holds "Overview One Account"

  Scenario: Accounts are ordered by id
    Given an account named "Overview Zebra" with a deposit of 100.00 on 2025-09-01
    And an account named "Overview Alpha" with a deposit of 200.00 on 2025-09-01
    When I list the accounts
    Then the account list holds "Overview Alpha" before "Overview Zebra"

  Scenario: Each account reports its own cash and securities
    Given an account named "Overview Counted" with a deposit of 500.00 on 2025-09-01
    When I list the accounts
    Then the account "Overview Counted" has cash 500.00 and 0 securities
