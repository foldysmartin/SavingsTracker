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
