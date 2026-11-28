Feature: Broker list
  Every broker with activity is listed, in broker id order. The list spans the whole database,
  so scenarios assert on the brokers they create rather than on the list's exact contents.

  Scenario: A broker with no activity is not listed
    Given a broker named "Overview Empty Broker"
    When I list the brokers
    Then the broker list does not hold "Overview Empty Broker"

  Scenario: One broker appears after a deposit
    Given a broker named "Overview One Broker" with a deposit of 500.00 on 2025-09-01
    When I list the brokers
    Then the broker list holds "Overview One Broker"

  Scenario: Brokers are ordered by id
    Given a broker named "Overview Zebra" with a deposit of 100.00 on 2025-09-01
    And a broker named "Overview Alpha" with a deposit of 200.00 on 2025-09-01
    When I list the brokers
    Then the broker list holds "Overview Alpha" before "Overview Zebra"

  Scenario: Each broker reports its own cash and securities
    Given a broker named "Overview Counted" with a deposit of 500.00 on 2025-09-01
    When I list the brokers
    Then the broker "Overview Counted" has cash 500.00 and 0 securities
