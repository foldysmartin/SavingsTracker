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
    Then the page shows today's refresh date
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
    Then the page reports "The rates could not be fetched:"
