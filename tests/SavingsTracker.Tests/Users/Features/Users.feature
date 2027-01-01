Feature: Users
  A user is known from the moment their first account is created, and is listed once.

  Scenario: A user is listed after a savings account is created
    When a savings account "Avanza" is created for the user "Anna"
    Then the listed users are Anna

  Scenario: A user is listed after a current account is created
    When a current account "Wallet" is created for the user "Anna"
    Then the listed users are Anna

  Scenario: A user with several accounts is listed once
    When a savings account "Avanza" is created for the user "Anna"
    And a savings account "Pension" is created for the user "Anna"
    And a current account "Wallet" is created for the user "Anna"
    Then the listed users are Anna

  Scenario: Another spelling of a name is the same user
    When a savings account "Avanza" is created for the user "Anna"
    And a current account "Wallet" is created for the user "ANNA"
    Then the listed users are Anna

  Scenario: Users are listed in name order
    When a savings account "Avanza" is created for the user "Maria"
    And a current account "Wallet" is created for the user "Erik"
    And a savings account "Avanza" is created for the user "Anna"
    Then the listed users are Anna, Erik, Maria
