Feature: Reverse proxy
  The app runs behind a reverse proxy, so it takes the client address from the forwarded headers.

  Scenario: Two forwarded clients have separate manual-entry limits
    Given a web account named "Proxy Separate Account"
    When the client 203.0.113.1 posts 6 manual transactions to "Proxy Separate Account"
    Then the response status is 429
    When the client 203.0.113.2 posts 1 manual transaction to "Proxy Separate Account"
    Then the response status is 200

  Scenario: One forwarded client is rate limited after five
    Given a web account named "Proxy Single Account"
    When the client 203.0.113.1 posts 5 manual transactions to "Proxy Single Account"
    Then the response status is 200
    When the client 203.0.113.1 posts 1 manual transaction to "Proxy Single Account"
    Then the response status is 429
