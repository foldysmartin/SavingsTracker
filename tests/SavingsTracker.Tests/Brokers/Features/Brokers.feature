Feature: Brokers list
  The home page lists every broker that has activity.

  Scenario: No broker has activity
    When I open the brokers list
    Then the page reports "No brokers yet."
    And the page reports "Import a file or add a transaction to create one."

  Scenario: A broker is listed with its cash and security count
    Given a web broker named "Northwind Trading"
    And the web broker has a deposit of 1000.00 on 2025-09-01
    And the web broker has a buy of ISIN IE00B77D4428 on 2025-09-02 for cost 100.00
    When I open the brokers list
    Then the page reports "Northwind Trading"
    And the page reports "900.00 SEK"
    And the row for "Northwind Trading" shows 1 securities

  Scenario: A new name opens that broker's page
    When I request a new broker named "foo  bar"
    Then the response redirects to "/brokers/Foo%20Bar"

  Scenario: A blank new name re-renders the list with an error
    When I request a new broker named "   "
    Then the page reports "Enter a broker name."
