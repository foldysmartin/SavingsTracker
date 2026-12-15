Feature: Exchange rates
  The rates page shows the stored reference rates and refreshes them on demand.

  Scenario: The page shows the empty state before any refresh
    When I open the rates page
    Then the page is titled "Exchange rates"
    And the page reports "No exchange rates yet."
    And the page reports "Refresh now"

  Scenario: A refresh stores the day's quotes and reports the date
    When I open the rates page
    And I refresh the rates
    Then the response status is 200
    And the page shows today's refresh date
    And the page reports "USD"

  Scenario: A second refresh performs no fetch and reports it is up to date
    When I open the rates page
    And I refresh the rates
    And I refresh the rates
    Then the page reports "Already up to date."
    And the rate feed was fetched once

  Scenario: A failing feed shows the fetch-failure banner
    Given the rate feed fails
    When I open the rates page
    And I refresh the rates
    Then the response status is 500
    And the page reports "The rates could not be fetched:"

  Scenario: A feed that cannot be read shows the read-failure banner
    Given the rate feed answers with something that is not a feed
    When I open the rates page
    And I refresh the rates
    Then the response status is 500
    And the page reports "The rates could not be read:"

  Scenario: A failing subscriber is a failed refresh and stores nothing
    Given a subscriber of refreshed exchange rates fails
    When I open the rates page
    And I refresh the rates
    Then the response status is 500
    And the page reports "The rates could not be stored:"
    And the page reports "Last refreshed: never"

  Scenario: A throwing subscriber is a failed refresh, is rolled back and leaves the app usable
    Given a subscriber of refreshed exchange rates throws once
    When I open the rates page
    And I refresh the rates
    Then the response status is 500
    And the page reports "The rates could not be stored."
    And the application logged the error "The subscriber threw."
    And the page reports "Last refreshed: never"
    When I refresh the rates
    Then the response status is 200
    And the page shows today's refresh date

  Scenario: A refresh that cannot be committed is a failed refresh and is logged
    Given a subscriber of refreshed exchange rates ends the unit of work early
    When I open the rates page
    And I refresh the rates
    Then the response status is 500
    And the page reports "The rates could not be stored."
    And the application logged the error "This SqliteTransaction has completed"
