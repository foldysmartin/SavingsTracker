Feature: Form contract
  Both POSTs require a valid antiforgery token and are rate limited per client.

  Scenario: A manual add without a token is rejected
    When I post a manual transaction to "Contract Account" without a token
    Then the response is 403

  Scenario: A manual add is rate limited after five
    Given a web account named "Contract Rate Account"
    When I post six manual transactions to "Contract Rate Account"
    Then the last manual response is 429

  Scenario: An import is rate limited after one in five seconds
    Given a web account named "Contract Import Account"
    When I post two imports to "Contract Import Account"
    Then the last import response is 429

  # Own database: a table of it is lost.
  Scenario: A form whose handler throws is a failure, not a refused token
    Given a database of its own
    When I open the rates page
    And the exchange rates are lost
    And I refresh the rates from the open page
    Then the response status is 500
    And the application logged the error "no such table: er_snapshot"
