Feature: Target allocation
  One target allocation applies to all users: a share for each category, together exactly 100 %.

  # Every scenario that reads or saves the target has a database of its own, because all tests would
  # otherwise share one target.

  Scenario: Everything is meant to be cash until a target is saved
    Given a database of its own
    Then the target allocation is Cash 100

  Scenario Outline: A saved target is read back exactly
    Given a database of its own
    When the target allocation is saved as <target>
    Then the target allocation is <target>

    Examples:
      | target                                              |
      | Stocks 60, Bonds 20, Gold 10, Cta 7, Cash 3         |
      | Stocks 33.33, Bonds 33.33, Gold 33.34               |
      | Stocks 99.9999999999999999, Cash 0.0000000000000001 |

  Scenario: A later target replaces the earlier one
    Given a database of its own
    And the target allocation is saved as Stocks 60, Bonds 20, Gold 20
    When the target allocation is saved as Cta 25, Cash 75
    Then the target allocation is Cta 25, Cash 75

  Scenario: Preparing the database again keeps a saved target
    Given a database of its own
    And the target allocation is saved as Stocks 60, Bonds 40
    When the schema scripts run again
    Then the target allocation is Stocks 60, Bonds 40

  Scenario: A save that is rolled back leaves the earlier target
    Given a database of its own
    And the target allocation is saved as Stocks 60, Bonds 40
    When the target allocation is saved as Gold 100 and the save is rolled back
    Then the target allocation is Stocks 60, Bonds 40

  Scenario Outline: A target that is not exactly 100 % is refused
    Given a database of its own
    And the target allocation is saved as Stocks 60, Bonds 40
    When someone tries to save the target allocation <target>
    Then the target allocation is refused because it adds up to <sum> %
    And the target allocation is Stocks 60, Bonds 40

    Examples:
      | target                                          | sum    |
      | Stocks 33.33, Bonds 33.33, Gold 33.33           | 99.99  |
      | Stocks 60, Bonds 20, Gold 10, Cta 5, Cash 5.01  | 100.01 |
      | Cash 0                                          | 0      |

  Scenario Outline: A damaged target is not guessed at
    Given a database of its own
    When the stored target for Gold is <damage>
    Then reading the target allocation fails because of Gold

    Examples:
      | damage       |
      | removed      |
      | set to "ten" |
      | set to "-1"  |

  Scenario: Each bucket is measured from its target
    When an allocation with Stocks 45000, Bonds 20000, Gold 10000, Cash 20000, Uncategorised 5000 is compared with the target Stocks 60, Bonds 20, Gold 10, Cash 10
    Then the distances are
      | bucket        | share | value  | drift |
      | Stocks        | -15   | -15000 | -25   |
      | Bonds         | 0     | 0      | 0     |
      | Gold          | 0     | 0      | 0     |
      | Cta           | 0     | 0      | none  |
      | Cash          | 10    | 10000  | 100   |
      | Uncategorised | 5     | 5000   | none  |

  Scenario: A category that is held without a target has no drift
    When an allocation with Stocks 750, Cta 250 is compared with the target Stocks 100
    Then the distances are
      | bucket        | share | value | drift |
      | Stocks        | -25   | -250  | -25   |
      | Bonds         | 0     | 0     | none  |
      | Gold          | 0     | 0     | none  |
      | Cta           | 25    | 250   | none  |
      | Cash          | 0     | 0     | none  |
      | Uncategorised | 0     | 0     | none  |

  Scenario: Half an öre is rounded away from zero in both directions
    # Half of the total, 100.01, is 50.005.
    When an allocation with Stocks 50.00, Bonds 50.01 is compared with the target Stocks 50, Bonds 50
    Then the distances in SEK are Stocks -0.01, Bonds 0.01

  Scenario: Shares and drift are not rounded
    When an allocation with Stocks 1, Bonds 2 is compared with the target Stocks 30, Bonds 70
    Then the share of Stocks is off by exactly 0.0333333333333333333333333333, a drift of 0.111111111111111111111111111

  Scenario: Without holdings, every category is short by its whole target
    When an allocation with Cash 0 is compared with the target Stocks 60, Cash 40
    Then the distances are
      | bucket        | share | value | drift |
      | Stocks        | -60   | 0     | -100  |
      | Bonds         | 0     | 0     | none  |
      | Gold          | 0     | 0     | none  |
      | Cta           | 0     | 0     | none  |
      | Cash          | -40   | 0     | -100  |
      | Uncategorised | 0     | 0     | none  |

  Scenario: With a loan as large as the holdings, each bucket is off by its value
    When an allocation with Stocks 1000, Cash -1000 is compared with the target Stocks 60, Cash 40
    Then the distances are
      | bucket        | share | value | drift |
      | Stocks        | -60   | 1000  | -100  |
      | Bonds         | 0     | 0     | none  |
      | Gold          | 0     | 0     | none  |
      | Cta           | 0     | 0     | none  |
      | Cash          | -40   | -1000 | -100  |
      | Uncategorised | 0     | 0     | none  |

  Scenario: Negative cash is measured like any other value while the total is positive
    When an allocation with Stocks 1250, Cash -250 is compared with the target Stocks 80, Cash 20
    Then the distances are
      | bucket        | share | value | drift |
      | Stocks        | 45    | 450   | 56.25 |
      | Bonds         | 0     | 0     | none  |
      | Gold          | 0     | 0     | none  |
      | Cta           | 0     | 0     | none  |
      | Cash          | -45   | -450  | -225  |
      | Uncategorised | 0     | 0     | none  |

  Scenario: There is no distance when the total is negative
    When an allocation with Stocks 1000, Cash -1000.01 is compared with the target Stocks 60, Cash 40
    Then there is no distance because the total -0.01 is negative

  Scenario Outline: An allocation in another currency cannot be compared
    Then comparing an allocation in USD with <values> fails

    Examples:
      | values     |
      | Cash 1000  |
      | Cash -1000 |
