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

  Scenario: The first other currency is the one reported
    Given a fresh account
    And a deposit of 100 EUR on 2025-09-01
    And a deposit of 100 USD on 2025-09-02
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

  Scenario: A buy with its fee in another currency is refused
    Given a fresh account
    And the security IE00B77D4428 is already stored
    And a buy of IE00B77D4428 with a fee in EUR on 2025-09-01
    When I apply them and record what is announced
    Then apply reports that the account holds SEK and not EUR
    And nothing was announced
    And there are 0 stored transactions

  Scenario: A sell with its fee in another currency is refused
    Given a fresh account
    And the security IE00B77D4428 is already stored
    And a buy of the security IE00B77D4428 on 2025-09-01
    And a sell of IE00B77D4428 with a fee in EUR on 2025-09-02
    When I apply them and record what is announced
    Then apply reports that the account holds SEK and not EUR
    And nothing was announced
    And there are 0 stored transactions

  Scenario: A dividend with its tax in another currency is refused
    Given a fresh account
    And the security IE00B77D4428 is already stored
    And a dividend of IE00B77D4428 with tax in EUR and an ADR fee in SEK on 2025-09-01
    When I apply them and record what is announced
    Then apply reports that the account holds SEK and not EUR
    And nothing was announced
    And there are 0 stored transactions

  Scenario: A dividend with its ADR fee in another currency is refused
    Given a fresh account
    And the security IE00B77D4428 is already stored
    And a dividend of IE00B77D4428 with tax in SEK and an ADR fee in EUR on 2025-09-01
    When I apply them and record what is announced
    Then apply reports that the account holds SEK and not EUR
    And nothing was announced
    And there are 0 stored transactions

  Scenario: Fees and tax in the account's currency are accepted
    Given a fresh account
    And the security IE00B77D4428 is already stored
    And a buy of IE00B77D4428 with a fee in SEK on 2025-09-01
    And a sell of IE00B77D4428 with a fee in SEK on 2025-09-02
    And a dividend of IE00B77D4428 with tax in SEK and an ADR fee in SEK on 2025-09-03
    When I apply them and record what is announced
    Then apply reports 3 written
    And there are 3 stored transactions
