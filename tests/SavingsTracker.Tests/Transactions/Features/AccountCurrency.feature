Feature: Account currency
  A transaction can only be written in the currency its account was created with.

  Scenario: A transaction in another currency is refused before anything is announced
    Given a fresh account
    And a deposit of 100 EUR on 2025-09-01
    When I apply them and record what is announced
    Then apply reports that the account holds SEK and not EUR
    And nothing was announced
    And there are 0 stored transactions

  Scenario: Nothing is written when a later transaction is in another currency
    Given a fresh account
    And a deposit of 100 on 2025-09-01
    And a deposit of 100 EUR on 2025-09-02
    When I apply them and record what is announced
    Then apply reports that the account holds SEK and not EUR
    And nothing was announced
    And there are 0 stored transactions

  Scenario: An account created in another currency accepts that currency
    Given a fresh account in EUR
    And a deposit of 100 EUR on 2025-09-01
    When I apply them and record what is announced
    Then apply reports 1 written
    And there are 1 stored transactions
