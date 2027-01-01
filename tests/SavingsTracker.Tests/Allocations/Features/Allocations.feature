Feature: Allocations
  The value of everything held, across all accounts, is spread over the security categories in SEK.

  Scenario: An empty tracker allocates nothing
    Given an empty allocation tracker
    Then the allocation total is 0.00 SEK
    And every allocation bucket is 0.00 SEK
    And every allocation share is 0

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

  Scenario: Accounts of one name that belong to two users add up
    Given an allocation savings account "Anna / Avanza" in SEK
    And an allocation savings account "Erik / Avanza" in SEK
    And an allocation current account "Anna / Wallet" in SEK
    And an allocation current account "Erik / Wallet" in SEK
    And the allocation security SE0000000001 has the security type "Common Stock"
    And the allocation security SE0000000001 is quoted at 100 SEK
    And the allocation security SE0000000001 is stored
    When the allocation account "Anna / Avanza" buys 10 of SE0000000001 for 1000.00
    And the allocation account "Erik / Avanza" buys 2 of SE0000000001 for 200.00
    And the cash of the allocation account "Anna / Wallet" is set to 3000.00
    And the cash of the allocation account "Erik / Wallet" is set to 500.00
    Then the allocation bucket Stocks is 1200.00 SEK
    And the allocation bucket Cash is 2300.00 SEK
    When the price of the allocation security SE0000000001 is refreshed to 120.50 the next day
    Then the allocation bucket Stocks is 1446.00 SEK

  Scenario: New exchange rates revalue the accounts of every user
    Given the allocation rates are refreshed with USD 1.0 and SEK 10.0 to the euro
    And an allocation savings account "Anna / Avanza" in SEK
    And an allocation savings account "Erik / Avanza" in SEK
    And an allocation current account "Anna / Wallet" in USD
    And an allocation current account "Erik / Wallet" in USD
    And the allocation security US0000000001 has the security type "Common Stock"
    And the allocation security US0000000001 is quoted at 10 USD
    And the allocation security US0000000001 is stored
    And the allocation account "Anna / Avanza" buys 3 of US0000000001 for 300.00
    And the allocation account "Erik / Avanza" buys 1 of US0000000001 for 100.00
    And the cash of the allocation account "Anna / Wallet" is set to 30.00
    And the cash of the allocation account "Erik / Wallet" is set to 20.00
    When a later allocation rate refresh quotes USD 1.0 and SEK 20.0 to the euro
    Then the allocation bucket Stocks is 800.00 SEK
    And the allocation bucket Cash is 600.00 SEK

  Scenario: Negative cash lowers Cash and the total
    Given an allocation current account "Current" in SEK
    When the cash of the allocation account "Current" is set to -300.00
    Then the allocation bucket Cash is -300.00 SEK
    And the allocation total is -300.00 SEK

  Scenario: A bought common stock is allocated to Stocks
    Given an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 has the security type "Common Stock"
    And the allocation security SE0000000001 is quoted at 100 SEK
    And the allocation security SE0000000001 is stored
    When the allocation account "Savings" buys 10 of SE0000000001 for 1000.00
    Then the allocation bucket Stocks is 1000.00 SEK
    And the allocation bucket Uncategorised is 0.00 SEK
    And the allocation bucket Cash is -1000.00 SEK
    And the allocation total is 0.00 SEK

  Scenario: A government bond ETP is allocated to Bonds
    Given an allocation savings account "Savings" in SEK
    And the allocation security SE0000000002 has the security type "ETP"
    And the allocation security SE0000000002 has the long name "iShares Govt Bond 15-30yr"
    And the allocation security SE0000000002 is quoted at 50 SEK
    And the allocation security SE0000000002 is stored
    When the allocation account "Savings" buys 4 of SE0000000002 for 200.00
    Then the allocation bucket Bonds is 200.00 SEK

  Scenario: A security with no guessed category is allocated to Uncategorised
    Given an allocation savings account "Savings" in SEK
    And the allocation security SE0000000003 is quoted at 25 SEK
    And the allocation security SE0000000003 is stored
    When the allocation account "Savings" buys 4 of SE0000000003 for 100.00
    Then the allocation bucket Uncategorised is 100.00 SEK
    And the allocation bucket Stocks is 0.00 SEK

  Scenario: Changing a category moves the value between buckets
    Given an allocation savings account "Savings" in SEK
    And the allocation security SE0000000003 is quoted at 25 SEK
    And the allocation security SE0000000003 is stored
    And the allocation account "Savings" buys 4 of SE0000000003 for 100.00
    When the allocation security SE0000000003 is categorised as Gold
    Then the allocation bucket Gold is 100.00 SEK
    And the allocation bucket Uncategorised is 0.00 SEK

  Scenario: A price change revalues the position
    Given an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 has the security type "Common Stock"
    And the allocation security SE0000000001 is quoted at 100 SEK
    And the allocation security SE0000000001 is stored
    And the allocation account "Savings" buys 10 of SE0000000001 for 1000.00
    When the price of the allocation security SE0000000001 is refreshed to 120.50 the next day
    Then the allocation bucket Stocks is 1205.00 SEK

  Scenario: A fully sold position is worth nothing
    Given an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 has the security type "Common Stock"
    And the allocation security SE0000000001 is stored
    And the allocation account "Savings" buys 10 of SE0000000001 for 1000.00
    When the allocation account "Savings" sells 10 of SE0000000001 for 1100.00
    Then the allocation bucket Stocks is 0.00 SEK
    And the allocation bucket Cash is 100.00 SEK

  Scenario: An unquoted security is worth nothing
    Given an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 has the security type "Common Stock"
    And the allocation security SE0000000001 has no quote
    And the allocation security SE0000000001 is stored
    When the allocation account "Savings" buys 10 of SE0000000001 for 1000.00
    Then the allocation bucket Stocks is 0.00 SEK

  Scenario: A category set before the buy decides the bucket
    Given an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 has the security type "Common Stock"
    And the allocation security SE0000000001 is stored
    And the allocation security SE0000000001 is categorised as Gold
    When the allocation account "Savings" buys 10 of SE0000000001 for 1000.00
    Then the allocation bucket Gold is 1000.00 SEK
    And the allocation bucket Stocks is 0.00 SEK

  Scenario: A buy before any price or category is valued at nothing in Uncategorised
    Given an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 is stored without allocations listening
    When the allocation account "Savings" buys 10 of SE0000000001 for 1000.00
    Then the allocation bucket Uncategorised is 0.00 SEK
    And the allocation bucket Stocks is 0.00 SEK
    When the allocation security SE0000000001 is announced at 100 SEK in the category Stocks
    Then the allocation bucket Stocks is 1000.00 SEK
    And the allocation bucket Uncategorised is 0.00 SEK

  Scenario: A price and category for a security nobody holds are kept for later
    Given an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 is stored without allocations listening
    When the allocation security SE0000000001 is announced at 100 SEK in the category Bonds
    And the allocation account "Savings" buys 3 of SE0000000001 for 300.00
    Then the allocation bucket Bonds is 300.00 SEK

  # The shares are worth more than they cost, so the bucket Cash also has another value before the buy.
  Scenario Outline: A category in an existing database keeps its bucket
    Given an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 is stored without allocations listening
    And the allocation database holds SE0000000001 at 100 SEK with the category code "<category>"
    And the allocation account "Savings" deposits 200.00
    When the allocation account "Savings" buys 3 of SE0000000001 for 200.00
    Then the allocation bucket <category> is 300.00 SEK
    And the allocation bucket Uncategorised is 0.00 SEK

    Examples:
      | category |
      | Cash     |
      | Bonds    |
      | Stocks   |
      | Gold     |
      | Cta      |

  Scenario: Cash in another currency is converted to SEK
    Given the allocation rates are refreshed with USD 1.10 and SEK 11.00 to the euro
    And an allocation current account "Dollars" in USD
    When the cash of the allocation account "Dollars" is set to 100.00
    Then the allocation bucket Cash is 1000.00 SEK

  Scenario: A security priced in another currency is valued in SEK
    Given the allocation rates are refreshed with USD 1.10 and SEK 11.00 to the euro
    And an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 has the security type "Common Stock"
    And the allocation security SE0000000001 is quoted at 10 USD
    And the allocation security SE0000000001 is stored
    When the allocation account "Savings" buys 10 of SE0000000001 for 1000.00
    Then the allocation bucket Stocks is 1000.00 SEK

  Scenario: A rate refresh revalues cash and positions
    Given the allocation rates are refreshed with USD 1.10 and SEK 11.00 to the euro
    And an allocation current account "Dollars" in USD
    And an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 has the security type "Common Stock"
    And the allocation security SE0000000001 is quoted at 10 USD
    And the allocation security SE0000000001 is stored
    And the cash of the allocation account "Dollars" is set to 100.00
    And the allocation account "Savings" deposits 1000.00
    And the allocation account "Savings" buys 10 of SE0000000001 for 1000.00
    When a later allocation rate refresh quotes USD 2.00 and SEK 11.00 to the euro
    Then the exchange rates were read 1 time by the last allocation update
    And the allocation bucket Cash is 550.00 SEK
    And the allocation bucket Stocks is 550.00 SEK
    And the allocation total is 1100.00 SEK

  Scenario: A rate refresh that changes nothing held reads no exchange rates
    Given an allocation savings account "Savings" in SEK
    And the allocation account "Savings" deposits 500.00
    When the allocation rates are refreshed with USD 1.10 and SEK 11.00 to the euro
    Then the exchange rates were read 0 times by the last allocation update
    And the allocation bucket Cash is 500.00 SEK

  Scenario: A price in another currency is converted when it changes
    Given the allocation rates are refreshed with USD 1.10 and SEK 11.00 to the euro
    And an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 has the security type "Common Stock"
    And the allocation security SE0000000001 is quoted at 10 USD
    And the allocation security SE0000000001 is stored
    And the allocation account "Savings" buys 10 of SE0000000001 for 1000.00
    When the price of the allocation security SE0000000001 is refreshed to 11 the next day
    Then the allocation bucket Stocks is 1100.00 SEK

  Scenario: Cash in another currency is converted at the default rates before any refresh
    Given an allocation current account "Euros" in EUR
    When the cash of the allocation account "Euros" is set to 100.00
    Then the allocation bucket Cash is 1100.00 SEK
    And the allocation total is 1100.00 SEK

  Scenario: A position bought and sold in one write is worth nothing
    Given an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 has the security type "Common Stock"
    And the allocation security SE0000000001 is quoted at 10 USD
    And the allocation security SE0000000001 is stored
    When the allocation account "Savings" buys and sells 10 of SE0000000001 in one write for 1000.00 each
    Then the allocation bucket Stocks is 0.00 SEK
    And the allocation bucket Cash is 0.00 SEK

  Scenario: Flows in SEK read no exchange rates
    Given an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 has the security type "Common Stock"
    And the allocation security SE0000000001 is stored
    When the allocation account "Savings" deposits 500.00
    And the allocation account "Savings" buys 2 of SE0000000001 for 200.00
    Then the exchange rates were read 0 times by the last allocation update
    And the allocation bucket Stocks is 200.00 SEK
    And the allocation bucket Cash is 300.00 SEK

  Scenario: Shares are each bucket's part of the total
    Given an allocation current account "Current" in SEK
    And an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 has the security type "Common Stock"
    And the allocation security SE0000000001 is quoted at 75 SEK
    And the allocation security SE0000000001 is stored
    And the cash of the allocation account "Current" is set to 250.00
    And the allocation account "Savings" deposits 750.00
    When the allocation account "Savings" buys 10 of SE0000000001 for 750.00
    Then the allocation bucket Stocks is 750.00 SEK
    And the allocation bucket Cash is 250.00 SEK
    And the allocation share of Stocks is 0.75
    And the allocation share of Cash is 0.25

  Scenario: Shares add up to one when the total is not zero
    Given an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 has the security type "Common Stock"
    And the allocation security SE0000000001 is stored
    And the allocation security SE0000000002 is stored
    And the allocation security SE0000000002 is categorised as Gold
    And the allocation account "Savings" deposits 1000.00
    When the allocation account "Savings" buys 5 of SE0000000001 for 500.00
    And the allocation account "Savings" buys 3 of SE0000000002 for 300.00
    Then the allocation share of Stocks is 0.5
    And the allocation share of Gold is 0.3
    And the allocation share of Cash is 0.2
    And the allocation shares add up to 1

  Scenario: Negative cash gives a negative share and larger shares for the rest
    Given an allocation current account "Current" in SEK
    And an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 has the security type "Common Stock"
    And the allocation security SE0000000001 is stored
    And the cash of the allocation account "Current" is set to -100.00
    And the allocation account "Savings" deposits 300.00
    When the allocation account "Savings" buys 3 of SE0000000001 for 300.00
    Then the allocation total is 200.00 SEK
    And the allocation share of Cash is -0.5
    And the allocation share of Stocks is 1.5
    And the allocation shares add up to 1

  Scenario: A zero total gives every share as zero
    Given an allocation current account "Current" in SEK
    And an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 has the security type "Common Stock"
    And the allocation security SE0000000001 is stored
    And the cash of the allocation account "Current" is set to -100.00
    And the allocation account "Savings" deposits 100.00
    When the allocation account "Savings" buys 1 of SE0000000001 for 100.00
    Then the allocation total is 0.00 SEK
    And the allocation bucket Cash is -100.00 SEK
    And the allocation bucket Stocks is 100.00 SEK
    And every allocation share is 0

  Scenario: Uncategorised has a share like any category
    Given an allocation current account "Current" in SEK
    And an allocation savings account "Savings" in SEK
    And the allocation security SE0000000003 is stored
    And the cash of the allocation account "Current" is set to 100.00
    And the allocation account "Savings" deposits 100.00
    When the allocation account "Savings" buys 1 of SE0000000003 for 100.00
    Then the allocation bucket Uncategorised is 100.00 SEK
    And the allocation share of Uncategorised is 0.5
    And the allocation share of Cash is 0.5

  Scenario: A position's value is rounded half away from zero to two decimals
    Given an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 has the security type "Common Stock"
    And the allocation security SE0000000001 is quoted at 0.335 SEK
    And the allocation security SE0000000001 is stored
    When the allocation account "Savings" buys 3 of SE0000000001 for 1.00
    Then the allocation bucket Stocks is 1.01 SEK

  Scenario: A buy of a security priced in another currency is valued at the default rates before any refresh
    Given an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 has the security type "Common Stock"
    And the allocation security SE0000000001 is quoted at 10 USD
    And the allocation security SE0000000001 is stored
    When the allocation account "Savings" buys 10 of SE0000000001 for 1000.00
    Then the allocation bucket Stocks is 1000.00 SEK

  Scenario: A new price in another currency is valued at the default rates before any refresh
    Given an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 has the security type "Common Stock"
    And the allocation security SE0000000001 is stored
    And the allocation account "Savings" buys 10 of SE0000000001 for 1000.00
    When a new price of 20 USD is published for the allocation security SE0000000001
    Then the allocation bucket Stocks is 2000.00 SEK

  Scenario: Several conversions in one update read the exchange rates once
    Given the allocation rates are refreshed with USD 1.10 and SEK 11.00 to the euro
    And an allocation savings account "Savings" in SEK
    And the allocation security SE0000000001 has the security type "Common Stock"
    And the allocation security SE0000000001 is quoted at 10 USD
    And the allocation security SE0000000001 is stored
    And the allocation security SE0000000002 has the security type "Common Stock"
    And the allocation security SE0000000002 is quoted at 10 USD
    And the allocation security SE0000000002 is stored
    When the allocation account "Savings" buys 10 of SE0000000001 and 10 of SE0000000002 in one write for 1000.00 each
    Then the exchange rates were read 1 time by the last allocation update
    And the allocation bucket Stocks is 2000.00 SEK

  Scenario: An update that needs no conversion reads no exchange rates
    Given an allocation savings account "Savings" in SEK
    When the allocation account "Savings" deposits 500.00
    Then the exchange rates were read 0 times by the last allocation update

