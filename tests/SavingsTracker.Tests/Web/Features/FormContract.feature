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

  Scenario: The limit on manual adds is counted per account
    Given a web account named "Anna / Contract Limited"
    And a web account named "Erik / Contract Limited"
    When I post six manual transactions to "Anna / Contract Limited"
    Then the last manual response is 429
    When I add a transaction to "Erik / Contract Limited"
      | kind    | date       | amount |
      | Deposit | 2025-09-01 | 100.00 |
    Then the response status is 200

  Scenario: The limit on imports is counted per account
    Given a web account named "Anna / Contract Limited"
    And a web account named "Erik / Contract Limited"
    When I post two imports to "Anna / Contract Limited"
    Then the last import response is 429
    When I import an empty file into "Erik / Contract Limited"
    Then the response status is 200

  Scenario: The new account form posts a user, a name and a currency
    When I open the home page
    Then the new account form posts the fields "user, name, currency"

  # Own database: a table of it is lost.
  Scenario: A form whose handler throws is a failure, not a refused token
    Given a database of its own
    When I open the rates page
    And the exchange rates are lost
    And I refresh the rates from the open page
    Then the response status is 500
    And the application logged the error "no such table: er_snapshot"
