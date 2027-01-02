Feature: Target allocation page
  A page of its own shows the target allocation that all users share, and saves another one.
  Targets are written in the order of the form: Stocks / Bonds / Gold / CTA / Cash, in percent.

  # Own database: the target is shared by all users, so every test would otherwise change it.
  Background:
    Given a database of its own

  Scenario: The navigation links to the target allocation
    When I open the home page
    Then the page links to "/target-allocation"

  Scenario: A new database has everything in cash
    When I open the target allocation page
    Then the page is titled "Target allocation"
    And the page reports "The target applies to all users."
    And the target fields show "0 / 0 / 0 / 0 / 100"

  Scenario: Saving a target reports it and keeps it
    When I save the target "60 / 20 / 10 / 0 / 10"
    Then the response status is 200
    And the page is titled "Target allocation"
    And the page reports "Target allocation updated."
    And the target fields show "60 / 20 / 10 / 0 / 10"
    When I open the target allocation page
    Then the target fields show "60 / 20 / 10 / 0 / 10"
    And the page does not report "Target allocation updated."

  Scenario Outline: A target is read as people write it
    When I save the target "<typed>"
    Then the response status is 200
    And the target fields show "<shown>"
    When I open the target allocation page
    Then the target fields show "<shown>"

    Examples:
      | typed                                     | shown                                     |
      | 62,5 / 37.5 / 0 / 0 / 0                   | 62.5 / 37.5 / 0 / 0 / 0                   |
      | 50.00 / 050 / +0.0 / -0 / 0               | 50 / 50 / 0 / 0 / 0                       |
      | 33.33 / 33.33 / 33.34 / blank / blank     | 33.33 / 33.33 / 33.34 / 0 / 0             |
      | 99.9999999999 / 0.0000000001 / 0 / 0 / 0  | 99.9999999999 / 0.0000000001 / 0 / 0 / 0  |

  Scenario: A field the form does not carry counts as zero
    When I save a target with only 100 for "gold"
    Then the response status is 200
    And the target fields show "0 / 0 / 100 / 0 / 0"

  Scenario: The filled-in target can be submitted again
    When I save the target "33.33 / 33.33 / 33.34 / 0 / 0"
    And I submit the target allocation form as it came back
    Then the response status is 200
    And the page reports "Target allocation updated."
    And the target fields show "33.33 / 33.33 / 33.34 / 0 / 0"
