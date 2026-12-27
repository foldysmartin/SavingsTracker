Feature: Security categories
  A security belongs to at most one category, and none is assigned when it is first stored.

  Scenario: A resolved security starts uncategorised
    Given the category security LU0000000001 is listed
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is uncategorised

  Scenario: A common stock is Stocks
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "Common Stock"
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is Stocks

  Scenario: An ADR is Stocks
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "ADR"
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is Stocks

  Scenario: A depositary receipt is Stocks
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "Depositary Receipt"
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is Stocks

  Scenario: A government bond ETP is Bonds
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "ETP"
    And the category security LU0000000001 has the long name "iShares Govt Bond 15-30yr"
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is Bonds

  Scenario: A treasury ETP is Bonds
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "ETP"
    And the category security LU0000000001 has the long name "Treasury Fund"
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is Bonds

  Scenario: A physical gold ETP is Gold
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "ETP"
    And the category security LU0000000001 has the long name "Invesco Physical Gold ETC"
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is Gold

  Scenario: A managed futures ETP is Cta
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "ETP"
    And the category security LU0000000001 has the long name "iMGP DBi Managed Futures"
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is Cta

  Scenario: A trend ETP is Cta
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "ETP"
    And the category security LU0000000001 has the long name "Trend Following Fund"
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is Cta

  Scenario: A money market ETP is Cash
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "ETP"
    And the category security LU0000000001 has the long name "Money Market Fund"
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is Cash

  Scenario: A liquidity ETP is Cash
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "ETP"
    And the category security LU0000000001 has the long name "Liquidity Fund"
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is Cash

  Scenario: Another ETP is Stocks
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "ETP"
    And the category security LU0000000001 has the long name "World Equity Fund"
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is Stocks

  Scenario: An ETP without a long name is Stocks
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "ETP"
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is Stocks

  Scenario: A gold word in a stock name does not make it Gold
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "Common Stock"
    And the category security LU0000000001 has the long name "Centerra Gold Inc."
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is Stocks

  Scenario: A security without a type is uncategorised
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the long name "Gold Fund"
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is uncategorised

  Scenario: An unknown type is uncategorised
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "Govt"
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is uncategorised

  Scenario: Keywords are matched without regard to case
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "ETP"
    And the category security LU0000000001 has the long name "INVESCO PHYSICAL GOLD ETC"
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is Gold

  Scenario Outline: A keyword inside another word does not count
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "ETP"
    And the category security LU0000000001 has the long name "<name>"
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is Stocks

    Examples:
      | name                   |
      | Marigold Equity Fund   |
      | Goldman Sachs US Stock |

  Scenario: An unquoted ETP with a long name is still categorised
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "ETP"
    And the category security LU0000000001 has the long name "Invesco Physical Gold ETC"
    And the category security LU0000000001 has no quote
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is Gold

  Scenario: A price refresh leaves the category unchanged
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "Common Stock"
    When the category security LU0000000001 is resolved
    And the category security LU0000000001 is refreshed with a new price the next day
    Then the stored category security LU0000000001 is Stocks

  Scenario: A priced common stock announces its price and then its category
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "Common Stock"
    When the category security LU0000000001 is resolved
    Then the category events are "PriceUpdated LU0000000001", "SecurityCategorised LU0000000001 Stocks"

  Scenario: An unquoted gold ETP announces only its category
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "ETP"
    And the category security LU0000000001 has the long name "Invesco Physical Gold ETC"
    And the category security LU0000000001 has no quote
    When the category security LU0000000001 is resolved
    Then the category events are "SecurityCategorised LU0000000001 Gold"

  Scenario: An uncategorised guess announces no category
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has no quote
    When the category security LU0000000001 is resolved
    Then the category events are none

  Scenario: Resolving a stored security again announces nothing
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "Common Stock"
    When the category security LU0000000001 is resolved
    And the category events are cleared
    And the category security LU0000000001 is resolved
    Then the category events are none

  Scenario: A failing category subscriber leaves nothing stored
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "Common Stock"
    And a category subscriber refuses every category
    When the category security LU0000000001 is resolved and the bus fails
    Then the category security LU0000000001 is not stored

  Scenario: Securities are listed by name with their category
    Given the category security LU0000000002 is listed
    And the category security LU0000000002 has the security type "Common Stock"
    And the category security LU0000000001 is listed
    And the category security LU0000000001 has no quote
    And the category security LU0000000003 is listed
    And the category security LU0000000003 has the security type "ETP"
    And the category security LU0000000003 has the long name "Invesco Physical Gold ETC"
    When the category security LU0000000002 is resolved
    And the category security LU0000000001 is resolved
    And the category security LU0000000003 is resolved
    Then the category list is "LU0000000001 unquoted none", "LU0000000002 priced Stocks", "LU0000000003 priced Gold"

  Scenario: A stored security is given a category
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 is already stored
    When the category security LU0000000001 is categorised as Bonds
    Then the category change succeeded
    And the stored category security LU0000000001 is Bonds
    And the category events are "SecurityCategorised LU0000000001 Bonds"

  Scenario: A stored category is changed
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "Common Stock"
    And the category security LU0000000001 is already stored
    When the category security LU0000000001 is categorised as Gold
    Then the category change succeeded
    And the stored category security LU0000000001 is Gold
    And the category events are "SecurityCategorised LU0000000001 Gold"

  Scenario: The same category is neither written nor announced
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "Common Stock"
    And the category security LU0000000001 is already stored
    When the category security LU0000000001 is categorised as Stocks
    Then the category change succeeded
    And the category events are none

  Scenario: An unknown security cannot be categorised
    When the category security LU0000000009 is categorised as Stocks
    Then the category change fails because LU0000000009 is unknown

  Scenario: A failing subscriber rolls the change back
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "Common Stock"
    And the category security LU0000000001 is already stored
    And a category subscriber refuses every category
    When the category security LU0000000001 is categorised as Gold
    Then the category change fails on the bus
    And the stored category security LU0000000001 is Stocks

  Scenario: A keyword inside a longer word does not match Gold
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "ETP"
    And the category security LU0000000001 has the long name "Goldman Sachs Equity ETF"
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is Stocks

  Scenario: A keyword inside a longer word does not match Cta
    Given the category security LU0000000001 is listed
    And the category security LU0000000001 has the security type "ETP"
    And the category security LU0000000001 has the long name "Trendyol Fund"
    When the category security LU0000000001 is resolved
    Then the stored category security LU0000000001 is Stocks
