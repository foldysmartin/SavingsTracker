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

  Scenario Outline: A target that cannot be used is refused and keeps what was typed
    When I save the target "60 / 20 / 10 / 0 / 10"
    And I save the target "<typed>"
    Then the response status is 400
    And the page reports "<message>"
    And the target fields show "<typed>"
    When I open the target allocation page
    Then the target fields show "60 / 20 / 10 / 0 / 10"

    Examples:
      | typed                                   | message                                              |
      | 60 / 20 / plenty / 0 / 20               | The target for Gold is not a number: plenty          |
      | 60 / 20 / 1,000.00 / 0 / 20             | The target for Gold is not a number: 1,000.00        |
      | 60 / 20 / 1e1 / 0 / 10                  | The target for Gold is not a number: 1e1             |
      | 60 / 20 / 30 / -0.01 / blank            | The target for CTA cannot be less than zero.         |
      | 60 / 20 / 10 / 5 / 0                    | The targets add up to 95 %, not 100 %.               |
      | 60 / 20 / 10 / 5 / 5,01                 | The targets add up to 100.01 %, not 100 %.           |
      | 33.33 / 33.33 / 33.33 / 0 / 0.009999999 | The targets add up to 99.999999999 %, not 100 %.     |
      | blank / blank / blank / blank / blank   | The targets add up to 0 %, not 100 %.                |

  Scenario Outline: Only the first bad field is reported, and the sum only when every field can be read
    When I save the target "<typed>"
    Then the response status is 400
    And the page reports "<message>"
    And the page does not report "<unreported>"

    Examples:
      | typed                     | message                                       | unreported               |
      | -1 / many / 0 / 0 / few   | The target for Stocks cannot be less than zero. | is not a number        |
      | 1 / many / -1 / 0 / few   | The target for Bonds is not a number: many    | cannot be less than zero |
      | 1 / 2 / 3 / 4 / few       | The target for Cash is not a number: few      | The targets add up to    |

  Scenario: Targets too large to multiply are refused like any other sum
    When I save the target "79228162514264337593543950335 / 79228162514264337593543950335 / 0 / 0 / 0"
    Then the response status is 400
    And the page reports "The targets add up to 158456325028528675187087900670 %, not 100 %."

  Scenario: Typed markup comes back encoded
    When I save the target ""><b>60</b> / 20 / 10 / 0 / 10"
    Then the response status is 400
    And the target fields show ""><b>60</b> / 20 / 10 / 0 / 10"
    And the page holds the text ""><b>60</b>" only encoded
    And the page holds the text "The target for Stocks is not a number: "><b>60</b>" only encoded

  Scenario: A form without a token is refused
    When I save the target "60 / 20 / 10 / 0 / 10" without a token
    Then the response is 403
    When I open the target allocation page
    Then the target fields show "0 / 0 / 0 / 0 / 100"

  Scenario: A target the database cannot write is a failed save and leaves the earlier one
    When I save the target "60 / 20 / 10 / 0 / 10"
    Given the database cannot write target allocation
    When I save the target "62,5 / 37.5 / blank / 0 / 0"
    Then the response status is 500
    And the page reports "The target allocation could not be saved."
    And the target fields show "62,5 / 37.5 / blank / 0 / 0"
    And the application logged the error "Saving the target allocation"
    When the database works again
    And I open the target allocation page
    Then the target fields show "60 / 20 / 10 / 0 / 10"
