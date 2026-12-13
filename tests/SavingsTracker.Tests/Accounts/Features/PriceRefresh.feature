Feature: Price refresh
  The accounts list refreshes the prices of the held securities on demand. A security is fetched at
  most once a day, so the outcomes of a later day are reported through the library's refresh.

  Scenario: The accounts list offers a price refresh
    When I open the accounts list
    Then the page reports "Refresh prices"

  Scenario: A price refresh without a token is refused
    When I post a price refresh without a token
    Then the response is 403

  Scenario: The button refreshes the held securities
    Given a web account named "Price Button"
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 100.00
    When I refresh the prices
    Then the page reports "Prices refreshed: 0 updated, 0 unchanged."

  Scenario: A changed price is counted as updated
    Given a web account named "Price Change"
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 100.00
    And the quote for US0378331005 changes to 240.00
    When the stored securities are refreshed on the following day
    Then the page reports "Prices refreshed: 1 updated, 0 unchanged."
