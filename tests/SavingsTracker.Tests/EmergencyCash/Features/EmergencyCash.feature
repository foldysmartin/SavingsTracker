Feature: Emergency cash
  A user can keep cash aside for emergencies. Their allocation leaves that cash out.

  Scenario: A user who saved nothing has no emergency cash
    Then the emergency cash of "Anna" is 0.00 SEK

  Scenario: A later save replaces the earlier amount
    Given "Anna" has saved 1000.00 SEK as emergency cash
    When "Anna" saves 1234.56 SEK as emergency cash
    Then the emergency cash of "Anna" is 1234.56 SEK

  Scenario: Saving zero restores the full allocation
    Given "Anna" has saved 1000.00 SEK as emergency cash
    When "Anna" saves 0.00 SEK as emergency cash
    And the emergency cash of "Anna" is left out of an allocation with Stocks 1000, Cash 3000
    Then the emergency cash of "Anna" is 0.00 SEK
    And the allocation without emergency cash has the values Stocks 1000, Cash 3000 and the total 4000
    And the allocation without emergency cash has the shares Stocks 0.25, Cash 0.75

  Scenario: Each user has an amount of their own
    Given "Anna" has saved 1000.00 SEK as emergency cash
    And "Erik" has saved 2000.00 SEK as emergency cash
    Then the emergency cash of "Anna" is 1000.00 SEK
    And the emergency cash of "Erik" is 2000.00 SEK
    When the emergency cash of "Anna" is left out of an allocation with Stocks 1000, Cash 3000
    Then the allocation without emergency cash has the values Stocks 1000, Cash 2000 and the total 3000
    When the emergency cash of "Erik" is left out of an allocation with Stocks 1000, Cash 3000
    Then the allocation without emergency cash has the values Stocks 1000, Cash 1000 and the total 2000

  Scenario: An amount below zero is refused
    Given "Anna" has saved 1000.00 SEK as emergency cash
    When "Anna" tries to save -0.01 SEK as emergency cash
    Then the emergency cash is refused because -0.01 SEK is negative
    And the emergency cash of "Anna" is 1000.00 SEK

  Scenario Outline: An amount in another currency is refused, whatever its sign
    Given "Anna" has saved 1000.00 SEK as emergency cash
    When "Anna" tries to save <amount> USD as emergency cash
    Then the emergency cash is refused because USD is not supported
    And the emergency cash of "Anna" is 1000.00 SEK

    Examples:
      | amount |
      | 100    |
      | -100   |

  Scenario: A save that is rolled back leaves the earlier amount
    Given "Anna" has saved 1000.00 SEK as emergency cash
    When "Anna" saves 2000.00 SEK as emergency cash and the save is rolled back
    Then the emergency cash of "Anna" is 1000.00 SEK

  Scenario Outline: The allocation leaves out no more than the cash it holds
    Given "Anna" has saved <saved> as emergency cash
    When the emergency cash of "Anna" is left out of an allocation with Stocks <stocks>, Cash <cash>
    Then the allocation without emergency cash has the values Stocks <stocks>, Cash <new cash> and the total <new total>
    And the allocation without emergency cash has the shares Stocks <stocks share>, Cash <cash share>

    Examples:
      | saved    | stocks | cash | new cash | new total | stocks share | cash share |
      | 1000 SEK | 1000   | 3000 | 2000     | 3000      | 1/3          | 2/3        |
      | 1000 SEK | 1000   | 600  | 0        | 1000      | 1            | 0          |
      | 1000 SEK | 1000   | -200 | -200     | 800       | 1.25         | -0.25      |
      | 1000 SEK | 0      | 500  | 0        | 0         | 0            | 0          |
      | nothing  | 1000   | 3000 | 3000     | 4000      | 0.25         | 0.75       |

  Scenario: Every bucket but cash keeps its value and gets a new share
    Given "Anna" has saved 1000.50 SEK as emergency cash
    When the emergency cash of "Anna" is left out of an allocation with Cash 1500.50, Bonds 100, Stocks 200, Gold 300, Cta 400, Uncategorised 500
    Then the allocation without emergency cash has the values Cash 500, Bonds 100, Stocks 200, Gold 300, Cta 400, Uncategorised 500 and the total 2000
    And the allocation without emergency cash has the shares Cash 0.25, Bonds 0.05, Stocks 0.1, Gold 0.15, Cta 0.2, Uncategorised 0.25

  Scenario: An allocation in another currency cannot be adjusted
    Given "Anna" has saved 1000.00 SEK as emergency cash
    Then leaving the emergency cash of "Anna" out of an allocation in USD fails
