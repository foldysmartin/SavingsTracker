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
      | target                                            |
      | Stocks 60, Bonds 20, Gold 10, Cta 7, Cash 3       |
      | Stocks 33.33, Bonds 33.33, Gold 33.34             |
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
