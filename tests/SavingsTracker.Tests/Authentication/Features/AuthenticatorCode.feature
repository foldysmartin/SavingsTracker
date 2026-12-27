Feature: Authenticator code
  A six-digit code from an authenticator app is accepted around its own 30 seconds, and only once.

  Background:
    Given the authenticator secret is "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ"
    And no code has been used

  Scenario: A missing secret is refused
    Given no authenticator secret is configured
    When the authenticator secret is loaded
    Then the authenticator secret is refused with MissingSecret

  Scenario: A blank secret is refused
    Given the authenticator secret is "  "
    When the authenticator secret is loaded
    Then the authenticator secret is refused with MissingSecret

  Scenario Outline: A secret that is not Base32 is refused
    Given the authenticator secret is "<secret>"
    When the authenticator secret is loaded
    Then the authenticator secret is refused with MalformedSecret

    Examples:
      | secret                            |
      | GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJ1  |
      | 8EZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ  |
      | GEZDGNBVGY3TQOJQ-GEZDGNBVGY3TQOJQ |
      | GEZDGNBVGY3TQOJQ=GEZDGNBVGY3TQOJQ |
      | ====                              |

  Scenario: A secret of fifteen bytes is refused
    Given the authenticator secret is "GEZDGNBVGY3TQOJQGEZDGNBV"
    When the authenticator secret is loaded
    Then the authenticator secret is refused with MalformedSecret

  Scenario Outline: A secret of a length no Base32 text has is refused
    Given the authenticator secret is "<secret>"
    When the authenticator secret is loaded
    Then the authenticator secret is refused with MalformedSecret

    Examples:
      | secret                            |
      | GEZDGNBVGY3TQOJQGEZDGNBVGYA       |
      | GEZDGNBVGY3TQOJQGEZDGNBVGY3TQA    |
      | GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQA |

  Scenario Outline: A secret that ends in the middle of a byte is refused
    Given the authenticator secret is "<secret>"
    When the authenticator secret is loaded
    Then the authenticator secret is refused with MalformedSecret

    Examples:
      | secret                          |
      | GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJ |
      | GEZDGNBVGY3TQOJQGEZDGNBVGZ      |

  Scenario Outline: A secret of at least sixteen bytes is accepted
    Given the authenticator secret is "<secret>"
    When the authenticator secret is loaded
    Then the authenticator secret is accepted

    Examples:
      | secret                           |
      | GEZDGNBVGY3TQOJQGEZDGNBVGY====== |
      | GEZDGNBVGY3TQOJQGEZDGNBVGY3Q==== |

  Scenario Outline: The way the secret is written does not matter
    Given the authenticator secret is "<secret>"
    When the code "287082" is entered at Unix time 59
    Then the code is accepted

    Examples:
      | secret                                   |
      | gezdgnbvgy3tqojqgezdgnbvgy3tqojq         |
      | GEZD GNBV GY3T QOJQ GEZD GNBV GY3T QOJQ  |
      | GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ======   |
      | gezd gnbv gy3t qojq GEZDGNBVGY3TQOJQ = = |

  Scenario: Formatting the secret as text does not show it
    When the authenticator secret is loaded
    Then formatting the authenticator secret shows only "AuthenticatorSecret"

  Scenario Outline: The published codes are accepted at their times
    When the code "<code>" is entered at Unix time <time>
    Then the code is accepted

    Examples:
      | time        | code   |
      | 59          | 287082 |
      | 1111111109  | 081804 |
      | 1111111111  | 050471 |
      | 1234567890  | 005924 |
      | 2000000000  | 279037 |
      | 20000000000 | 353130 |

  Scenario Outline: A code is accepted one step early or late
    When the code "081804" is entered at Unix time <time>
    Then the code is accepted
    And the stored step is now "37037036"

    Examples:
      | time       |
      | 1111111050 |
      | 1111111080 |
      | 1111111139 |

  Scenario Outline: A code is refused two steps early or late
    When the code "081804" is entered at Unix time <time>
    Then the code is refused with IncorrectCode

    Examples:
      | time       |
      | 1111111049 |
      | 1111111140 |

  Scenario Outline: A code that is not the expected six digits is refused
    When the code "<code>" is entered at Unix time 59
    Then the code is refused with IncorrectCode
    And no step is stored

    Examples:
      | code     |
      | 287083   |
      | 28708    |
      | 2870820  |
      | 287 082  |
      | 28708a   |
      | -87082   |
      | ２８７０８２   |

  Scenario: An empty code is refused
    When the code "" is entered at Unix time 59
    Then the code is refused with IncorrectCode

  Scenario: Spaces around a code are ignored
    When the code "  287082 " is entered at Unix time 59
    Then the code is accepted

  Scenario: A used code is refused
    Given the code "081804" was accepted at Unix time 1111111109
    When the code "081804" is entered at Unix time 1111111111
    Then the code is refused with CodeAlreadyUsed
    And the stored step is now "37037036"

  Scenario: A used code is refused after a restart
    Given the code "081804" was accepted at Unix time 1111111109
    And the app has restarted with the stored step
    When the code "081804" is entered at Unix time 1111111109
    Then the code is refused with CodeAlreadyUsed

  Scenario: An older code is refused after a newer one
    Given the code "050471" was accepted at Unix time 1111111109
    When the code "081804" is entered at Unix time 1111111109
    Then the code is refused with CodeAlreadyUsed
    And the stored step is now "37037037"

  Scenario: A newer code is accepted after an older one
    Given the code "081804" was accepted at Unix time 1111111109
    When the code "050471" is entered at Unix time 1111111109
    Then the code is accepted
    And the stored step is now "37037037"

  Scenario: A code shared by two neighbouring steps is accepted once
    Given the code "186519" was accepted at Unix time 1112380680
    When the code "186519" is entered at Unix time 1112380710
    Then the code is refused with CodeAlreadyUsed
    And the stored step is now "37079357"

  Scenario: An incorrect code leaves the stored step as it was
    Given the code "081804" was accepted at Unix time 1111111109
    When the code "123456" is entered at Unix time 1111111111
    Then the code is refused with IncorrectCode
    And the stored step is now "37037036"

  Scenario Outline: No code is accepted while the stored step is unreadable
    Given the stored step is "<step>"
    When the code "<code>" is entered at Unix time 59
    Then the code is refused with MalformedLastUsedStep
    And the stored step is now "<step>"

    Examples:
      | step                 | code   |
      | one                  | 287082 |
      | 1.5                  | 287082 |
      | -1                   | 287082 |
      | 99999999999999999999 | 287082 |
      | one                  | 123456 |

  Scenario: An empty stored step is unreadable
    Given the stored step is ""
    When the code "287082" is entered at Unix time 59
    Then the code is refused with MalformedLastUsedStep

  Scenario: A step that cannot be read signs nobody in
    Given reading the stored step fails
    When the code "287082" is entered at Unix time 59
    Then the failure reaches the caller

  Scenario: A step that cannot be written signs nobody in
    Given writing the stored step fails
    When the code "287082" is entered at Unix time 59
    Then the failure reaches the caller
    And no step is stored

  Scenario: A code is still usable after a failed write
    Given writing the stored step fails
    And the code "287082" is entered at Unix time 59
    And writing the stored step works again
    When the code "287082" is entered at Unix time 59
    Then the code is accepted

  Scenario: Parallel sign-ins with one code let exactly one through
    When the code "287082" is entered 20 times in parallel at Unix time 59, in 50 separate rounds
    Then the code is accepted exactly 1 time in every round
