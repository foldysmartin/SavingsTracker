Feature: Cash allocations
  A user's allocation holds the cash of their accounts in the Cash category.

  Scenario: A user without accounts has nothing allocated
    Given an allocation current account "Anna / Wallet" in SEK
    And the cash of the allocation account "Anna / Wallet" is set to 500.00
    When I read the allocation of "Anna"
    Then the allocation total is 500.00 SEK
    When I read the allocation of "Erik"
    Then the allocation total is 0.00 SEK
    And every allocation bucket is 0.00 SEK
    And every allocation share is 0

  Scenario: A user with only a current account has everything in Cash
    Given an allocation current account "Anna / Wallet" in SEK
    When the cash of the allocation account "Anna / Wallet" is set to 500.00
    And I read the allocation of "Anna"
    Then the allocation bucket Cash is 500.00 SEK
    And the allocation share of Cash is 1
    And the allocation total is 500.00 SEK
    And the allocation shares add up to 1

  Scenario: Savings account cash is allocated to Cash
    Given an allocation savings account "Savings" in SEK
    When the allocation account "Savings" deposits 1000.00
    Then the allocation bucket Cash is 1000.00 SEK
    And the allocation total is 1000.00 SEK

  Scenario: A write without transactions leaves the allocation as it was
    Given an allocation savings account "Savings" in SEK
    And the allocation account "Savings" deposits 1000.00
    When the allocation is given no transactions for "Savings"
    Then the allocation total is 1000.00 SEK

  Scenario: An interest payment adds to Cash
    Given an allocation savings account "Savings" in SEK
    When the allocation account "Savings" deposits 1000.00
    And the allocation account "Savings" is paid interest of 12.50
    Then the allocation bucket Cash is 1012.50 SEK

  Scenario: Capital gains tax subtracts from Cash
    Given an allocation savings account "Savings" in SEK
    When the allocation account "Savings" deposits 1000.00
    And the allocation account "Savings" pays capital gains tax of 30.00
    Then the allocation bucket Cash is 970.00 SEK

  Scenario: Lending interest subtracts from Cash
    Given an allocation savings account "Savings" in SEK
    When the allocation account "Savings" deposits 1000.00
    And the allocation account "Savings" records lending interest of 5.00
    Then the allocation bucket Cash is 995.00 SEK

  Scenario: A dividend adds its net amount to Cash
    Given an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 is stored
    When the allocation account "Savings" receives a dividend of 100.00 on SE0000000001 with tax 15.00 and fee 1.00
    Then the allocation bucket Cash is 84.00 SEK

  Scenario: A buy reduces Cash
    Given an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 is stored
    When the allocation account "Savings" deposits 5000.00
    And the allocation account "Savings" buys 8 of SE0000000001 for 3622.46
    Then the allocation bucket Cash is 1377.54 SEK

  Scenario: A sell adds to Cash
    Given an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 is stored
    When the allocation account "Savings" buys 8 of SE0000000001 for 800.00
    And the allocation account "Savings" sells 3 of SE0000000001 for 450.00
    Then the allocation bucket Cash is -350.00 SEK

  Scenario: A current account's cash is its latest value
    Given an allocation current account "Current" in SEK
    When the cash of the allocation account "Current" is set to 500.00
    And the cash of the allocation account "Current" is set to 200.00
    Then the allocation bucket Cash is 200.00 SEK

  Scenario: Two accounts add up in Cash
    Given an allocation savings account "Savings" in SEK
    And an allocation current account "Current" in SEK
    When the allocation account "Savings" deposits 1000.00
    And the cash of the allocation account "Current" is set to 250.00
    Then the allocation bucket Cash is 1250.00 SEK
    And the allocation total is 1250.00 SEK

  Scenario: Negative cash lowers Cash and the total
    Given an allocation current account "Current" in SEK
    When the cash of the allocation account "Current" is set to -300.00
    Then the allocation bucket Cash is -300.00 SEK
    And the allocation total is -300.00 SEK
