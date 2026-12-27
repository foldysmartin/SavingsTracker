Feature: Credentials
  One configured username and password sign in, and each username gets a limited number of attempts.

  Background:
    Given the configured username is "saver"
    And the configured password hash is made from "correct horse"

  Scenario: Complete settings are accepted
    When the credentials are loaded
    Then the credentials are accepted

  Scenario: A missing username is refused
    Given no username is configured
    When the credentials are loaded
    Then the credentials are refused with MissingUsername

  Scenario: A blank username is refused
    Given the configured username is "  "
    When the credentials are loaded
    Then the credentials are refused with MissingUsername

  Scenario: A missing password hash is refused
    Given no password hash is configured
    When the credentials are loaded
    Then the credentials are refused with MissingPasswordHash

  Scenario: A blank password hash is refused
    Given the configured password hash is "  "
    When the credentials are loaded
    Then the credentials are refused with MissingPasswordHash

  Scenario: A password hash that is not Base64 is refused
    Given the configured password hash is "not a hash!"
    When the credentials are loaded
    Then the credentials are refused with MalformedPasswordHash

  Scenario: A password hash with another version marker is refused
    Given the configured password hash is 61 bytes starting with 0
    When the credentials are loaded
    Then the credentials are refused with MalformedPasswordHash

  Scenario: A password hash that is one byte too short is refused
    Given the configured password hash is 60 bytes starting with 1
    When the credentials are loaded
    Then the credentials are refused with MalformedPasswordHash

  Scenario: The correct username and password sign in
    When "saver" signs in with "correct horse"
    Then the sign-in succeeds

  Scenario: A wrong password is refused
    When "saver" signs in with "wrong horse"
    Then the sign-in is refused with IncorrectCredentials

  Scenario: A wrong username is refused
    When "spender" signs in with "correct horse"
    Then the sign-in is refused with IncorrectCredentials

  Scenario: The username is case-sensitive
    When "Saver" signs in with "correct horse"
    Then the sign-in is refused with IncorrectCredentials

  Scenario: A password hash made with fewer iterations still signs in
    Given the configured password hash is made from "correct horse" with 1000 iterations
    When "saver" signs in with "correct horse"
    Then the sign-in succeeds

  Scenario: The fifth attempt within a minute is still checked
    Given "saver" has made 4 failed attempts at second 0
    When "saver" signs in correctly at second 59
    Then the sign-in succeeds

  Scenario: The sixth attempt within a minute is refused even when it is correct
    Given "saver" has made 5 failed attempts at second 0
    When "saver" signs in correctly at second 59
    Then the sign-in is refused with TooManyAttempts

  Scenario: Successful attempts count towards the limit
    Given "saver" has made 5 successful attempts at second 0
    When "saver" signs in correctly at second 1
    Then the sign-in is refused with TooManyAttempts

  Scenario: Attempts with another username do not count
    Given "spender" has made 5 failed attempts at second 0
    When "saver" signs in correctly at second 1
    Then the sign-in succeeds

  Scenario: An unknown username is limited too
    Given "spender" has made 5 failed attempts at second 0
    When "spender" signs in with "correct horse"
    Then the sign-in is refused with TooManyAttempts

  Scenario: The limit resets one minute after the first attempt
    Given "saver" has made 1 failed attempts at second 0
    And "saver" has made 4 failed attempts at second 50
    When "saver" signs in correctly at second 60
    Then the sign-in succeeds

  Scenario: Refused attempts do not extend the minute
    Given "saver" has made 5 failed attempts at second 0
    And "saver" has been refused 3 times at second 59
    When "saver" signs in correctly at second 60
    Then the sign-in succeeds

  Scenario: A new minute has a limit of its own
    Given "saver" has made 5 failed attempts at second 0
    And "saver" has made 5 failed attempts at second 60
    When "saver" signs in correctly at second 61
    Then the sign-in is refused with TooManyAttempts

  Scenario: Parallel attempts let exactly five through
    Given the configured password hash is made from "correct horse" with 1 iterations
    When "saver" signs in correctly 20 times in parallel, in 50 separate rounds
    Then exactly 5 sign-ins succeed in every round
