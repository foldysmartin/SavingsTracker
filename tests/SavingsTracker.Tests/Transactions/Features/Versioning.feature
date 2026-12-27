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

  Scenario: Another writer that takes the version first is a version conflict
    Given a fresh account
    And a deposit of 100 on 2025-09-01
    When I apply them while another writer stores a deposit first
    Then apply reports a version conflict between 1 and 2

  Scenario: A database failure is not reported as a duplicate or a conflict
    Given a fresh account
    And a deposit of 100 on 2025-09-01
    When I apply them while the disk is full
    Then apply fails with the database's own error

  Scenario: An account in an existing database still accepts transactions
    Given an account in SEK whose creation row has the kind "AccountCreated"
    And a deposit of 100 on 2025-09-01
    When I apply them and record what is announced
    Then apply reports 1 written
    And the stored transaction list has 1 transaction
    And the account version is 2
