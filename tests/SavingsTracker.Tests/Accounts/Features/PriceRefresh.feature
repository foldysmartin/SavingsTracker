Feature: Price refresh
  The home page refreshes the prices of the held securities on demand. A security is fetched at
  most once a day.

  # Own database: a price refresh fetches and changes the prices of every test's securities,
  # and some scenarios move the clock.
  Background:
    Given a database of its own

  Scenario: The home page offers a price refresh
    When I open the home page
    Then the page reports "Refresh prices"

  Scenario: A price refresh without a token is refused
    When I post a price refresh without a token
    Then the response is 403

  Scenario: Pressing the button again the same day fetches nothing
    Given a web account named "Price Button"
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 100.00
    When I refresh the prices
    And I refresh the prices
    Then the page reports "Already up to date."
    And the page does not report "Prices refreshed:"
    And the price services received 2 requests

  Scenario: A held security without a quote is up to date
    Given the web quote service has no price for US0378331005
    And a web account named "Unquoted Holder"
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 100.00
    When I refresh the prices
    Then the page reports "Already up to date."
    And the price services received 2 requests

  Scenario: Holding no securities is up to date
    When I refresh the prices
    Then the response status is 200
    And the page reports "Already up to date."

  Scenario: A fully sold position is not refreshed
    Given a web account named "Fully Sold"
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 100.00
    And the web account has a sell of ISIN US0378331005 on 2025-09-03 for proceeds 100.00
    And a day has passed
    When I refresh the prices
    Then the page reports "Already up to date."
    And the price services received 2 requests

  Scenario: A changed price is counted as updated
    Given a web account named "Price Change"
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 100.00
    And the quote for US0378331005 changes to 240.00
    And a day has passed
    When I refresh the prices
    Then the response status is 200
    And the page reports "Prices refreshed: 1 updated, 0 unchanged."
    And the price services received 3 requests

  Scenario: The securities of every user are refreshed, and one that two users hold is requested once
    Given a web account named "Anna / Avanza"
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 100.00
    And the web account has a buy of ISIN IE00B77D4428 on 2025-09-02 for cost 100.00
    And a web account named "Erik / Avanza"
    And the web account has a buy of ISIN US5949181045 on 2025-09-02 for cost 100.00
    And the web account has a buy of ISIN IE00B77D4428 on 2025-09-02 for cost 100.00
    And the quote for US0378331005 changes to 240.00
    And the quote for US5949181045 changes to 415.00
    And a day has passed
    When I refresh the prices
    Then the response status is 200
    And the page reports "Prices refreshed: 2 updated, 1 unchanged."
    And the refresh requested the prices of IE00B77D4428, US0378331005, US5949181045

  Scenario: The daily close is the price, also when the quoted market price is old
    Given a web account named "Stale Market Price"
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 100.00
    And the quote for US0378331005 changes to 240.00
    And the quoted market price of US0378331005 is still 45.93
    And a day has passed
    When I refresh the prices
    And I open the account page for "Stale Market Price"
    Then the row "US0378331005" shows "240.00" under "Value"

  Scenario: An unchanged price is counted as unchanged
    Given a web account named "Price Unchanged"
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 100.00
    And a day has passed
    When I refresh the prices
    Then the page reports "Prices refreshed: 0 updated, 1 unchanged."
    And the price services received 3 requests

  Scenario: A throttled quote service leaves the remaining securities unrefreshed
    Given a web account named "Price Throttled"
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 100.00
    And the web account has a buy of ISIN US5949181045 on 2025-09-02 for cost 100.00
    And the quote for US0378331005 answers 429
    And a day has passed
    When I refresh the prices
    Then the response status is 500
    And the page reports "The price service is limiting requests; 2 securities were not refreshed."
    And the page does not report "Already up to date."
    And the page does not report "Prices refreshed:"
    And the price services received 5 requests

  Scenario: A single unrefreshed security is counted in the singular
    Given a web account named "Price Throttled Once"
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 100.00
    And the quote for US0378331005 answers 429
    And a day has passed
    When I refresh the prices
    Then the response status is 500
    And the page reports "The price service is limiting requests; 1 security was not refreshed."

  Scenario: A failing security is listed beside the refreshed ones
    Given a web account named "Price Failing"
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 100.00
    And the web account has a buy of ISIN US5949181045 on 2025-09-02 for cost 100.00
    And the quote for US0378331005 answers 500
    And the quote for US5949181045 changes to 415.00
    And a day has passed
    When I refresh the prices
    Then the response status is 500
    And the page reports "Prices refreshed: 1 updated, 0 unchanged."
    And the page reports "The security US0378331005 could not be refreshed: the service answered 500."

  Scenario: A new price a subscriber refuses is refreshed and its message set aside
    Given a web account named "Price Refused"
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 100.00
    And a subscriber of price updates fails
    And the quote for US0378331005 changes to 240.00
    And a day has passed
    When I refresh the prices
    Then the response status is 200
    And the page reports "Prices refreshed: 1 updated, 0 unchanged."
    And only the PriceUpdated message is set aside

  Scenario: A new price whose message cannot be stored is a failed refresh
    Given a web account named "Price Unsent"
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 100.00
    And no PriceUpdated message can be stored
    And the quote for US0378331005 changes to 240.00
    And a day has passed
    When I refresh the prices
    Then the response status is 500
    And the page reports "The security US0378331005 could not be refreshed: it could not be stored: "
    And the application logged the error "The message PriceUpdated could not be stored:"

  Scenario: A new price in another currency is converted at the default rates before any rate refresh
    Given the security US0378331005 is quoted in USD
    And a web account named "Price Default Rates"
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 100.00
    And the quote for US0378331005 changes to 240.00
    And a day has passed
    When I refresh the prices
    Then the response status is 200
    And the page reports "Prices refreshed: 1 updated, 0 unchanged."
    When I open the account page for "Price Default Rates"
    Then the row "US0378331005" shows "2,400.00" under "Value"

  Scenario: A changed price changes the value the account page shows
    Given a web account named "Revalued Holder"
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 100.00
    And the quote for US0378331005 changes to 240.00
    And a day has passed
    When I refresh the prices
    And I open the account page for "Revalued Holder"
    Then the row "US0378331005" shows "240.00" under "Value"

  Scenario: A price the database cannot write is a failed refresh, is rolled back and leaves the app usable
    Given a web account named "Price Unwritten"
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 100.00
    And the quote for US0378331005 changes to 240.00
    And the database cannot write prices
    And a day has passed
    When I refresh the prices
    Then the response status is 500
    And the page reports "The security US0378331005 could not be refreshed"
    When the database works again
    And I refresh the prices
    Then the response status is 200
    And the page reports "Prices refreshed: 1 updated, 0 unchanged."

  Scenario: A failure outside the refresh is a failed refresh and is logged
    Given the clock fails
    When I refresh the prices
    Then the response status is 500
    And the page reports "The prices could not be refreshed."
    And the application logged the error "The clock failed."
