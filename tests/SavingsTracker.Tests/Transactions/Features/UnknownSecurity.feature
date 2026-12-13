Feature: Unknown securities
  A buy, sell or dividend can only be written once its security is stored.

  Scenario: A buy of a security that is not stored is refused
    Given a fresh account
    And a buy of the security US5949181045 on 2025-09-01
    When I apply them and commit
    Then apply reports the unknown security US5949181045
    And there are 0 stored transactions

  Scenario: A sell of a security that is not stored is refused
    Given a fresh account
    And a sell of the security US5949181045 on 2025-09-01
    When I apply them and commit
    Then apply reports the unknown security US5949181045
    And there are 0 stored transactions

  Scenario: A dividend of a security that is not stored is refused
    Given a fresh account
    And a dividend of the security US5949181045 on 2025-09-01
    When I apply them and commit
    Then apply reports the unknown security US5949181045
    And there are 0 stored transactions

  Scenario: Nothing is written when a later transaction names an unknown security
    Given a fresh account
    And a deposit of 100 on 2025-09-01
    And a buy of the security US5949181045 on 2025-09-02
    And a buy of the security US0231351067 on 2025-09-03
    When I apply them and commit
    Then apply reports the unknown security US5949181045
    And there are 0 stored transactions

  Scenario: A deposit needs no security
    Given a fresh account
    And a deposit of 100 on 2025-09-01
    When I apply them and commit
    Then apply reports 1 written
