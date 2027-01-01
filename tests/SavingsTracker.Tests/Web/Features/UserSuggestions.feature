Feature: User suggestions
  The form for a new account suggests the users who already have one. Any other name can still be typed.

  Scenario: The form suggests the user of a new savings account
    When I create a savings account named "Anna / Avanza"
    And I open the home page
    Then the new account form suggests the user "Anna" once

  Scenario: The form suggests the user of a new current account
    When I create a current account named "Anna / Wallet"
    And I open the home page
    Then the new account form suggests the user "Anna" once

  Scenario: A user with several accounts is suggested once
    When I create a savings account named "Anna / Avanza"
    And I create a savings account named "Anna / Pension"
    And I create a current account named "Anna / Wallet"
    And I open the home page
    Then the new account form suggests the user "Anna" once

  Scenario: A name that is not suggested can be typed and creates a new user
    Given a savings account named "Anna / Avanza"
    When I open the home page
    Then the new account form does not suggest the user "Erik"
    When I create a savings account named "Erik / Avanza"
    Then the response status is 200
    And the page is titled "Erik – Avanza"
    When I open the home page
    Then the new account form suggests the user "Anna" once
    And the new account form suggests the user "Erik" once

  Scenario: A user name with special characters is encoded in the page
    When I create a savings account named "Avanza" for the user "<b>Ann "A" O'Hara & Co</b>"
    And I open the home page
    Then the new account form suggests the user "<b>Ann "A" O'Hara & Co</b>" once
    And the page holds the user "<b>Ann "A" O'Hara & Co</b>" only encoded

  Scenario: The form still suggests users after a name was refused
    Given a savings account named "Anna / Avanza"
    When I create a savings account named " " for the user "Anna"
    Then the response status is 400
    And the new account form suggests the user "Anna" once

  Scenario: The form still suggests users after the account turned out to exist
    Given a savings account named "Anna / Avanza"
    When I create a savings account named "Anna / Avanza"
    Then the response status is 409
    And the new account form suggests the user "Anna" once

  Scenario: The form still suggests users after a failed save, but not the user who was not saved
    # Own database: its broken storage would fail the saves of other tests.
    Given a database of its own
    And a savings account named "Anna / Avanza"
    And no SavingsAccountCreated message can be stored
    When I create a savings account named "Erik / Avanza"
    Then the response status is 500
    And the new account form suggests the user "Anna" once
    And the new account form does not suggest the user "Erik"

  Scenario: The form still suggests users while the overview is behind
    # Own database: its failing subscriber would receive the messages of other tests.
    Given a database of its own
    And a savings account named "Anna / Avanza"
    And a subscriber of created savings accounts fails
    When I create a savings account named "Anna / Pension"
    Then the page reports "Saved. Totals are still updating; reload to see them."
    And the new account form suggests the user "Anna" once

  Scenario: The form still suggests users after a price refresh
    # Own database: a price refresh covers the accounts of every test.
    Given a database of its own
    And a savings account named "Anna / Avanza"
    When I refresh the prices
    Then the response status is 200
    And the new account form suggests the user "Anna" once
