Feature: Transaction versioning
  The account's version counter advances once per stored row, and apply never commits. The
  creation row occupies version 1, so the first real transaction is version 2.

  Scenario: Applying transactions advances the account version
    Given a fresh account
    When I apply 3 transactions
    Then apply reports 3 written
    And the account version is 4

  Scenario: The counter continues across applies
    Given a fresh account
    When I apply 3 transactions
    Then the account version is 4
    When I apply 2 more transactions
    Then apply reports 2 written
    And the account version is 6

  Scenario: Rolling back discards the applied rows
    Given a fresh account
    When I apply 1 transaction and roll back
    Then the stored transaction list is empty
    And the account version is 1

  Scenario: A committed apply keeps its rows and version
    Given a fresh account
    When I apply 1 transaction and commit
    Then the stored transaction list has 1 transaction
    And the account version is 2
