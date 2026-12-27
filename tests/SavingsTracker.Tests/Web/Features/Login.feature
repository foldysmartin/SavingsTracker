Feature: Login
  Every page and form needs a login. Only the login page and the static files are open to anyone.

  Scenario Outline: A signed-out visitor who opens a page is sent to the login page
    When the visitor opens "<path>"
    Then the visitor is redirected to "/login"

    Examples:
      | path                              |
      | /                                 |
      | /securities                       |
      | /rates                            |
      | /accounts/Nest%20Egg              |
      | /accounts/Nest%20Egg/transactions |
      | /no-such-page                     |

  Scenario Outline: A form posted while signed out changes nothing
    Given stored accounts and a visitor who is signed out
    When the visitor submits the <form> form with a valid token
    Then the visitor is redirected to "/login"
    And nothing that is stored has changed
    And no outside service was called

    Examples:
      | form              |
      | current account   |
      | savings account   |
      | cash              |
      | transaction       |
      | import            |
      | security category |
      | price refresh     |
      | rates refresh     |

  Scenario Outline: The same form posted while signed in is stored
    Given stored accounts and a visitor who is signed in
    When the visitor submits the <form> form with a valid token
    Then the login host answers 200
    And something that is stored has changed

    Examples:
      | form              |
      | current account   |
      | savings account   |
      | cash              |
      | transaction       |
      | import            |
      | security category |
      | price refresh     |
      | rates refresh     |

  Scenario: The login page is open and asks for a username and a password
    When the visitor opens "/login"
    Then the login host answers 200
    And the login page has a "text" field "username" that autocompletes "username"
    And the login page has a "password" field "password" that autocompletes "current-password"
    And the login page has no navigation

  Scenario: The stylesheet is open
    When the visitor opens "/css/app.css"
    Then the login host answers 200

  Scenario: A correct sign-in opens every page
    When the visitor signs in correctly
    Then the visitor is redirected to "/"
    When the visitor opens "/"
    Then the login host answers 200
    When the visitor opens "/no-such-page"
    Then the login host answers 404

  Scenario: The login cookie is persistent and hidden from scripts
    When the visitor signs in correctly
    Then the login cookie lasts 14 days
    And the login cookie is HttpOnly and SameSite Lax
    And the login cookie is not marked Secure

  Scenario: The login cookie is marked Secure over HTTPS
    When the visitor signs in correctly over HTTPS
    Then the visitor is redirected to "/"
    And the login cookie is marked Secure

  Scenario: The keys that protect the login are kept beside the database
    When the visitor signs in correctly
    Then the folder "keys" beside the database holds a key

  Scenario Outline: Wrong details are refused without saying which one is wrong
    When the visitor signs in as "<username>" with "<password>"
    Then the login host answers 400
    And the login page reports "The sign-in details are not correct."
    And no login cookie is issued
    When the visitor opens "/"
    Then the visitor is redirected to "/login"

    Examples:
      | username   | password              |
      | test-saver | wrong horse           |
      | test-saver |                       |
      | someone    | correct horse battery |
      | Test-Saver | correct horse battery |
      |            |                       |

  Scenario: A sign-in without any fields is an ordinary refusal
    When the visitor signs in without any fields
    Then the login host answers 400
    And the login page reports "The sign-in details are not correct."

  Scenario: A refused sign-in keeps the username but not the password
    When the visitor signs in as "<b>someone</b>" with "wrong horse"
    Then the login page keeps the username "<b>someone</b>"
    And the login page does not contain "wrong horse"
    And the login page does not contain "<b>"

  Scenario: The sixth attempt with a username is refused even when it is correct
    Given the visitor has failed to sign in 5 times as "test-saver"
    When the visitor signs in correctly
    Then the login host answers 429
    And the login page reports "Too many attempts. Try again in a minute."
    And no login cookie is issued

  Scenario: Another username still gets its own attempts
    Given the visitor has failed to sign in 6 times as "someone"
    When the visitor signs in correctly
    Then the visitor is redirected to "/"

  Scenario: The attempts are counted anew once the clock has moved on
    Given the visitor has failed to sign in 6 times as "test-saver"
    And 1 days have passed for the login
    When the visitor signs in correctly
    Then the visitor is redirected to "/"

  Scenario: A sign-in without a token is refused
    When the visitor signs in correctly without a token
    Then the login host answers 403
    And no login cookie is issued

  Scenario: A refused sign-in is logged without what was submitted
    Given the visitor has failed to sign in 6 times as "someone"
    When the visitor signs in correctly
    Then the login warnings logged "IncorrectCredentials" 5 times
    And the login warnings logged "TooManyAttempts" 1 times
    And the log never mentions "someone"
    And the log never mentions "wrong horse"
    And the log never mentions "test-saver"
    And the log never mentions "correct horse battery"

  Scenario: The login ends after 14 days without a visit
    Given the visitor is signed in
    And 14 days have passed for the login
    When the visitor opens "/"
    Then the visitor is redirected to "/login"

  Scenario: A visit renews the login
    Given the visitor is signed in
    And 13 days have passed for the login
    When the visitor opens "/"
    Then the login host answers 200
    Given 13 days have passed for the login
    When the visitor opens "/"
    Then the login host answers 200

  Scenario Outline: Missing or malformed credentials are reported by setting name
    Given login settings with the username "<username>" and the password hash "<hash>"
    When the login settings are checked in <environment>
    Then the only problem is "<problem>"

    Examples:
      | username   | hash   | environment | problem                                                           |
      |            | hidden | Development | Authentication:Username is not set.                               |
      |            | hidden | Production  | Authentication:Username is not set.                               |
      | test-saver |        | Development | Authentication:PasswordHash is not set.                           |
      | test-saver |        | Production  | Authentication:PasswordHash is not set.                           |
      | test-saver | hidden | Development | Authentication:PasswordHash is not a hash made by PasswordHasher. |
      | test-saver | hidden | Production  | Authentication:PasswordHash is not a hash made by PasswordHasher. |

  Scenario Outline: Usable credentials have no problems
    Given login settings with usable credentials
    When the login settings are checked in <environment>
    Then there are no problems

    Examples:
      | environment |
      | Development |
      | Production  |

  Scenario Outline: The app does not start without usable credentials
    When the app is started with the username "<username>" and the password hash "<hash>"
    Then the app exits with code 1
    And the app writes only "<problem>" to standard error
    And the app has not created a database

    Examples:
      | username   | hash   | problem                                                           |
      |            |        | Authentication:Username is not set.                               |
      | test-saver | hidden | Authentication:PasswordHash is not a hash made by PasswordHasher. |
