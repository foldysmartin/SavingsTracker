Feature: Login
  Every page and form needs a login. Only the login page and the static files are open to anyone.

  Scenario Outline: A signed-out visitor who opens a page is sent to the login page
    When the visitor opens "<path>"
    Then the visitor is asked to sign in to reach "<path>"

    Examples:
      | path                                   |
      | /                                      |
      | /securities                            |
      | /rates                                 |
      | /target-allocation                     |
      | /accounts/Anna                         |
      | /accounts/Anna/Nest%20Egg              |
      | /accounts/Anna/Nest%20Egg/transactions |
      | /rates?view=a%26b&page=2               |
      | /no-such-page                          |

  Scenario Outline: A form posted while signed out changes nothing
    # Own database: it checks everything that is stored, and it moves the clock.
    Given a database of its own
    And stored accounts and a visitor who is signed out
    When the visitor submits the <form> form with a valid token
    Then the visitor is asked to sign in to reach "<page>"
    And nothing that is stored has changed
    And no outside service was called

    Examples:
      | form              | page                      |
      | current account   | /                         |
      | savings account   | /                         |
      | cash              | /accounts/Anna/Wallet     |
      | transaction       | /accounts/Anna/Nest%20Egg |
      | import            | /accounts/Anna/Nest%20Egg |
      | security category | /securities               |
      | price refresh     | /                         |
      | rates refresh     | /rates                    |
      | emergency cash    | /accounts/Anna            |
      | target allocation | /target-allocation        |

  Scenario Outline: The same form posted while signed in is stored
    # Own database: it checks everything that is stored, and it moves the clock.
    Given a database of its own
    And stored accounts and a visitor who is signed in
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
      | emergency cash    |
      | target allocation |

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

  Scenario Outline: Signing in returns to the requested page
    When the visitor opens "<address>"
    And the visitor follows the redirect
    And the visitor fills in the open login page correctly
    Then the visitor is redirected to "<address>"

    Examples:
      | address                    |
      | /rates                     |
      | /rates?view=a%26b&page=2   |
      | /accounts/Anna             |
      | /accounts/Anna%20Karin     |
      | /accounts/Anna/Nest%20Egg  |
      | /accounts/Anna/Sp%C3%B6ket |
      | /accounts/Anna/50%25       |
      | /login-help                |

  Scenario: Signing in after posting a form returns to the page that shows it
    When the visitor submits the emergency cash form with a valid token
    And the visitor follows the redirect
    And the visitor fills in the open login page correctly
    Then the visitor is redirected to "/accounts/Anna"

  Scenario: A refused sign-in keeps the page to return to
    When the visitor opens "/rates?page=2"
    And the visitor follows the redirect
    And the visitor fills in the open login page wrongly
    Then the login host answers 400
    And the login page returns to "/rates?page=2"
    When the visitor fills in the open login page correctly
    Then the visitor is redirected to "/rates?page=2"

  Scenario Outline: A return address that is not a page of the app is replaced by the home page
    When the visitor opens "/login?returnUrl=<encoded address>"
    Then the login page returns to "/"
    When the visitor signs in correctly after changing the return address to "<encoded address>"
    Then the visitor is redirected to "/"
    When the visitor opens "/login?returnUrl=<encoded address>"
    Then the visitor is redirected to "/"

    Examples:
      | encoded address            |
      |                            |
      | rates                      |
      | https://example.com/rates  |
      | //example.com              |
      | /%5Cexample.com            |
      | /rates%5C                  |
      | /%09/example.com           |
      | /rates%0D%0AX-Header:1     |
      | /accounts/Anna/Sp%C3%B6ket |
      | /login                     |
      | /login?returnUrl=/rates    |
      | /login%23top               |
      | /logout                    |
      | /logout?now=1              |

  Scenario: The login page sends a signed-in visitor on
    Given the visitor is signed in
    When the visitor opens "/login?returnUrl=/rates"
    Then the visitor is redirected to "/rates"
    When the visitor opens "/login"
    Then the visitor is redirected to "/"

  Scenario: Every page links to signing out
    Given the visitor is signed in
    When the visitor opens "/"
    Then the page links to "/logout" as "Sign out"

  Scenario: Signing out is confirmed first
    Given the visitor is signed in
    When the visitor opens "/logout"
    Then the login host answers 200
    And the page asks "Sign out of SavingsTracker?" with a "Sign out" button that posts to "/logout"
    When the visitor opens "/"
    Then the login host answers 200

  Scenario: Signing out ends the login
    Given the visitor is signed in
    When the visitor signs out
    Then the visitor is redirected to "/login"
    When the visitor opens "/"
    Then the visitor is asked to sign in to reach "/"

  Scenario: Signing out without a token is refused
    Given the visitor is signed in
    When the visitor signs out without a token
    Then the login host answers 403
    When the visitor opens "/"
    Then the login host answers 200

  Scenario: A login survives a restart
    Given the visitor is signed in
    When the app restarts with the same settings
    And the visitor opens "/"
    Then the login host answers 200

  Scenario Outline: Changing a credential ends every login
    Given the visitor is signed in
    When the app restarts with a different <setting>
    And the visitor opens "/"
    Then the visitor is asked to sign in to reach "/"

    Examples:
      | setting              |
      | username             |
      | password hash        |
      | authenticator secret |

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
    Then the visitor is asked to sign in to reach "/"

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
    # Own database: it moves the clock.
    Given a database of its own
    And the visitor has failed to sign in 6 times as "test-saver"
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
    # Own database: it moves the clock.
    Given a database of its own
    And the visitor is signed in
    And 14 days have passed for the login
    When the visitor opens "/"
    Then the visitor is asked to sign in to reach "/"

  Scenario: A visit renews the login
    # Own database: it moves the clock.
    Given a database of its own
    And the visitor is signed in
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

  Scenario: The login page asks for a code when a secret is configured
    Given the app asks for an authenticator code
    When the visitor opens "/login"
    Then the login page has a "text" field "code" that autocompletes "one-time-code"
    And the code field shows a number pad and is empty

  Scenario: Without a secret the login page asks for no code and a warning is logged
    When the visitor opens "/login"
    Then the login page has no code field
    And the login warnings logged "Authentication:AuthenticatorSecret is not set" 1 times
    When the visitor signs in as "test-saver" with "wrong horse"
    Then the login page has no code field
    When the visitor signs in correctly
    Then the visitor is redirected to "/"
    And there is no last-used-step file beside the database

  Scenario: A correct code signs in and is stored as used
    Given the app asks for an authenticator code
    When the visitor signs in with the current code
    Then the visitor is redirected to "/"
    And the last-used-step file beside the database holds a step
    And the login warnings logged "Authentication:AuthenticatorSecret is not set" 0 times
    When the visitor opens "/"
    Then the login host answers 200

  Scenario Outline: A wrong code is refused like a wrong password
    Given the app asks for an authenticator code
    When the visitor signs in with <a code>
    Then the login host answers 400
    And the login page reports "The sign-in details are not correct."
    And the code field shows a number pad and is empty
    And the login page keeps the username "test-saver"
    And no login cookie is issued
    And the login warnings logged "IncorrectCode" 1 times

    Examples:
      | a code        |
      | a wrong code  |
      | an empty code |

  Scenario: A form without the code field is refused when a code is needed
    Given the app asks for an authenticator code
    When the visitor signs in correctly
    Then the login host answers 400
    And the login page reports "The sign-in details are not correct."
    And no login cookie is issued

  Scenario: A code works once
    Given the app asks for an authenticator code
    When the visitor signs in with the current code
    Then the visitor is redirected to "/"
    When the visitor signs out
    And the visitor signs in with the same code
    Then the login host answers 400
    And the login page reports "The sign-in details are not correct."
    And no login cookie is issued
    And the login warnings logged "CodeAlreadyUsed" 1 times
    And the log never mentions the entered code or the authenticator secret
    When the visitor signs in with the next code
    Then the visitor is redirected to "/"

  Scenario: A used code stays used after a restart
    Given the app asks for an authenticator code
    When the visitor signs in with the current code
    Then the visitor is redirected to "/"
    When the visitor signs out
    And the app restarts with the same settings
    And the visitor signs in with the same code
    Then the login host answers 400
    And no login cookie is issued

  Scenario: A wrong password does not use up the code
    Given the app asks for an authenticator code
    When the visitor signs in with a wrong password and the current code
    Then the login host answers 400
    And the login page reports "The sign-in details are not correct."
    And no login cookie is issued
    And the login warnings logged "IncorrectCredentials" 1 times
    When the visitor signs in with the same code
    Then the visitor is redirected to "/"

  Scenario: Wrong codes count towards the attempts
    Given the app asks for an authenticator code
    And the visitor has entered a wrong code 5 times
    When the visitor signs in with the current code
    Then the login host answers 429
    And the login page reports "Too many attempts. Try again in a minute."
    And no login cookie is issued

  Scenario: A damaged last used step closes the sign-in until its file is deleted
    Given the app asks for an authenticator code
    And the last-used-step file is damaged
    When the visitor signs in with the current code
    Then the login host answers 500
    And the login page reports "Sign-in is not available."
    And no login cookie is issued
    And one error is logged that names the last-used-step file and says to delete it
    When the last-used-step file is deleted
    And the visitor signs in with the same code
    Then the visitor is redirected to "/"

  Scenario: A last used step that cannot be written refuses the sign-in
    Given the app asks for an authenticator code
    And the last-used-step file cannot be written
    When the visitor signs in with the current code
    Then the login host answers 500
    And the login page reports "Sign-in is not available."
    And no login cookie is issued
    And one error is logged that names the last-used-step file and says why access failed

  Scenario Outline: No code and no secret reaches the log
    Given the app asks for an authenticator code
    And the last-used-step file <state>
    When the visitor signs in with a wrong code
    Then the log never mentions the entered code or the authenticator secret
    When the visitor signs in with the current code
    Then the log never mentions the entered code or the authenticator secret

    Examples:
      | state             |
      | has no step yet   |
      | is damaged        |
      | cannot be written |

  Scenario Outline: An unusable authenticator secret is reported by setting name
    Given login settings with the username "test-saver" and the authenticator secret "<secret>"
    When the login settings are checked in <environment>
    Then the only problem is "<problem>"

    Examples:
      | secret                           | environment | problem                                                                      |
      |                                  | Production  | Authentication:AuthenticatorSecret is not set.                               |
      |                                  | Staging     | Authentication:AuthenticatorSecret is not set.                               |
      | TOOSHORT                         | Development | Authentication:AuthenticatorSecret is not a Base32 key of at least 16 bytes. |
      | TOOSHORT                         | Production  | Authentication:AuthenticatorSecret is not a Base32 key of at least 16 bytes. |
      | 01890189018901890189018901890189 | Development | Authentication:AuthenticatorSecret is not a Base32 key of at least 16 bytes. |
      | 01890189018901890189018901890189 | Production  | Authentication:AuthenticatorSecret is not a Base32 key of at least 16 bytes. |

  Scenario: Development needs no authenticator secret
    Given login settings with the username "test-saver" and the authenticator secret ""
    When the login settings are checked in Development
    Then there are no problems

  Scenario: Problems with the credentials and the secret are reported together
    Given login settings with the username "" and the authenticator secret ""
    When the login settings are checked in Production
    Then the problems are "Authentication:Username is not set." and "Authentication:AuthenticatorSecret is not set."

  Scenario: Outside Development the app does not start without an authenticator secret
    When the app is started in Production without an authenticator secret
    Then the app exits with code 1
    And the app writes only "Authentication:AuthenticatorSecret is not set." to standard error
    And the app has not created a database
