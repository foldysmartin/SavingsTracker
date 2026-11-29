Feature: Cash-only transaction kinds
  Interest payments add to cash, capital gains tax subtracts, and neither creates a security.

  Scenario: An interest payment adds to cash
    Given a fresh account
    And a deposit of 1000.00 on 2025-09-01
    And an interest payment of 12.50 on 2025-09-02
    When I apply them and commit
    Then the overview cash is 1012.50

  Scenario: A capital gains tax subtracts from cash
    Given a fresh account
    And a deposit of 1000.00 on 2025-09-01
    And a capital gains tax of 30.00 on 2025-09-03
    When I apply them and commit
    Then the overview cash is 970.00
  Scenario: A cash-only kind creates no security
    Given a fresh account
    And an interest payment of 12.50 on 2025-09-04
    When I apply them and commit
    Then the overview has no securities
    And the overview cash is 12.50
