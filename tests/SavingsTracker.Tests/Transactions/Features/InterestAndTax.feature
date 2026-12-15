Feature: Interest and capital gains tax transactions
  Cash-only kinds round-trip through storage and read back as themselves.

  Scenario: An interest payment round-trips
    Given a fresh account
    And an interest payment of 12.50 on 2025-09-01
    When I apply them and commit
    Then the stored transaction is an interest payment of 12.50 on 2025-09-01

  Scenario: A capital gains tax round-trips
    Given a fresh account
    And a capital gains tax of 30.00 on 2025-09-02
    When I apply them and commit
    Then the stored transaction is a capital gains tax of 30.00 on 2025-09-02

  Scenario: The two kinds coexist on one day
    Given a fresh account
    And an interest payment of 5.00 on 2025-09-03
    And a capital gains tax of 7.00 on 2025-09-03
    When I apply them and commit
    Then there are 2 stored transactions

  Scenario: A deposit above the 32-bit minor unit range round-trips
    Given a fresh account
    And a deposit of 30000000.00 on 2025-09-01
    When I apply them and commit
    Then there is one deposit of 30000000.00 on 2025-09-01
    And the overview cash is 30000000.00
