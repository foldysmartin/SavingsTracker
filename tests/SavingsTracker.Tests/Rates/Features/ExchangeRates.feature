Feature: Exchange rates
  The rates page shows the stored reference rates and refreshes them on demand.

  # Own database: exchange rates revalue the accounts of every test.
  Background:
    Given a database of its own

  Scenario: The page shows the default rates before any refresh
    When I open the rates page
    Then the page is titled "Exchange rates"
    And the page reports "Last refreshed: 2000-01-01"
    And the row "EUR" shows "1.00" under "Rate in EUR"
    And the row "USD" shows "0.91" under "Rate in EUR"
    And the row "GBP" shows "1.18" under "Rate in EUR"
    And the row "SEK" shows "0.09" under "Rate in EUR"
    And the page reports "Refresh now"

  Scenario: A refresh stores the day's quotes and reports the date
    When I open the rates page
    And I refresh the rates
    Then the response status is 200
    And the page shows today's refresh date
    And the page reports "USD"
    And the page reports "The rates were refreshed."
    And the page does not report "Already up to date."

  Scenario: A second refresh performs no fetch and reports it is up to date
    When I open the rates page
    And I refresh the rates
    And I refresh the rates
    Then the page reports "Already up to date."
    And the page does not report "The rates were refreshed."
    And the rate feed was fetched once

  Scenario: A failing feed shows the fetch-failure banner
    Given the rate feed fails
    When I open the rates page
    And I refresh the rates
    Then the response status is 500
    And the page reports "The rates could not be fetched:"
    And the page does not report "The rates were refreshed."
    And the page does not report "Already up to date."

  Scenario: A feed that cannot be read shows the read-failure banner
    Given the rate feed answers with something that is not a feed
    When I open the rates page
    And I refresh the rates
    Then the response status is 500
    And the page reports "The rates could not be read:"

  Scenario: A feed with a rate of zero is refused and the stored rates stay in use
    Given the rate feed quotes SEK at 0
    When I open the rates page
    And I refresh the rates
    Then the response status is 500
    And the page reports "The rates could not be read: the feed quotes a rate that is not above zero: SEK 0"
    And the page reports "Last refreshed: 2000-01-01"
    And the row "SEK" shows "0.09" under "Rate in EUR"

  Scenario: A failing subscriber is a failed refresh and keeps the stored rates
    Given a subscriber of refreshed exchange rates fails
    When I open the rates page
    And I refresh the rates
    Then the response status is 500
    And the page reports "The rates could not be stored:"
    And the application logged the error "The subscriber failed."
    And the page reports "Last refreshed: 2000-01-01"

  Scenario: A throwing subscriber is a failed refresh, is rolled back and leaves the app usable
    Given a subscriber of refreshed exchange rates throws once
    When I open the rates page
    And I refresh the rates
    Then the response status is 500
    And the page reports "The rates could not be stored: The subscriber threw."
    And the application logged the error "The subscriber threw."
    And the page reports "Last refreshed: 2000-01-01"
    When I refresh the rates
    Then the response status is 200
    And the page shows today's refresh date

  Scenario: A refresh that cannot be committed is a failed refresh and is logged
    Given a subscriber of refreshed exchange rates ends the unit of work early
    When I open the rates page
    And I refresh the rates
    Then the response status is 500
    And the page reports "The rates could not be stored: This SqliteTransaction has completed"
    And the application logged the error "This SqliteTransaction has completed"
