Feature: Securities page
  The securities page lists every stored security with its category and lets the category be
  changed.

  # Own database: the page lists and changes the securities of every test.
  Background:
    Given a database of its own

  Scenario: The page lists the securities by name with their ISINs
    Given the web security US0378331005 is stored
    And the web security SE0000108656 is stored
    When I open the securities page
    Then the page is titled "Securities"
    And the page reports "SE0000108656"
    And the page reports "US0378331005"
    And the securities page lists SE0000108656 before US0378331005

  Scenario: An uncategorised security shows a disabled, selected placeholder
    Given the web security US0378331005 is stored
    When I open the securities page
    Then the category form of US0378331005 offers the Uncategorised placeholder
    And the category form of US0378331005 offers the categories Cash, Bonds, Stocks, Gold and CTA

  Scenario: A categorised security shows its category and no placeholder
    Given the web security US0378331005 is stored
    And the web security US0378331005 is categorised as Stocks
    When I open the securities page
    Then the category form of US0378331005 has Stocks selected
    And the category form of US0378331005 does not offer the Uncategorised placeholder

  Scenario: The navigation links to the securities page
    When I open the home page
    Then the page links to "/securities"

  Scenario: An empty database shows the empty state
    When I open the securities page
    Then the page reports "No securities yet."

  Scenario: Saving a category for an uncategorised security
    Given the web security US0378331005 is stored
    When I save the category Gold for the security US0378331005
    Then the response status is 200
    And the page reports "Saved US0378331005 NAME: Gold"
    And the category form of US0378331005 has Gold selected
    And the category form of US0378331005 does not offer the Uncategorised placeholder
    And the web security US0378331005 has the category Gold

  Scenario: Saving the current category changes nothing
    Given the web security US0378331005 is stored
    And the web security US0378331005 is categorised as Stocks
    When I save the category Stocks for the security US0378331005
    Then the page reports "Saved US0378331005 NAME: Stocks"
    And the web security US0378331005 has the category Stocks

  Scenario: The CTA category is saved with its label
    Given the web security US0378331005 is stored
    When I save the category Cta for the security US0378331005
    Then the page reports "Saved US0378331005 NAME: CTA"
    And the web security US0378331005 has the category Cta

  Scenario: An unknown ISIN shows the unknown-security banner
    Given the web security SE0000108656 is stored
    When I save the category Gold for the security US0378331005
    Then the page reports "Unknown security US0378331005"
    And the response status is 404

  Scenario: An invalid category shows an error banner and changes nothing
    Given the web security US0378331005 is stored
    And the web security US0378331005 is categorised as Bonds
    When I save the category Silver for the security US0378331005
    Then the page reports "Silver is not a category."
    And the response status is 400
    And the web security US0378331005 has the category Bonds

  Scenario: An empty category shows the choose-a-category banner and changes nothing
    Given the web security US0378331005 is stored
    And the web security US0378331005 is categorised as Bonds
    When I save an empty category for the security US0378331005
    Then the page reports "Choose a category."
    And the response status is 400
    And the web security US0378331005 has the category Bonds

  Scenario: A missing category shows the choose-a-category banner and changes nothing
    Given the web security US0378331005 is stored
    And the web security US0378331005 is categorised as Bonds
    When I save no category for the security US0378331005
    Then the page reports "Choose a category."
    And the response status is 400
    And the web security US0378331005 has the category Bonds

  Scenario: An invalid ISIN shows an error banner
    Given the web security SE0000108656 is stored
    When I save the category Gold for the security NOTANISIN
    Then the page reports "NOTANISIN is not a valid ISIN."
    And the response status is 400

  Scenario: A category a subscriber refuses is saved and its message set aside
    Given the web security US0378331005 is stored
    And the web security US0378331005 is categorised as Bonds
    And a subscriber of security categories fails
    When I save the category Gold for the security US0378331005
    Then the response status is 200
    And the page reports "Saved US0378331005 NAME: Gold"
    And the web security US0378331005 has the category Gold
    And only the SecurityCategorised message is set aside

  Scenario: A category whose message cannot be stored shows a failure banner and keeps the old category
    Given the web security US0378331005 is stored
    And the web security US0378331005 is categorised as Bonds
    And no SecurityCategorised message can be stored
    When I save the category Gold for the security US0378331005
    Then the page reports "The category of US0378331005 could not be saved."
    And the response status is 500
    And the application logged the error "The message SecurityCategorised could not be stored:"
    And the web security US0378331005 has the category Bonds

  Scenario: A category the database cannot write shows a failure banner and leaves the app usable
    Given the web security US0378331005 is stored
    And the web security US0378331005 is categorised as Bonds
    And the database cannot write categories
    When I save the category Gold for the security US0378331005
    Then the page reports "The category of US0378331005 could not be saved."
    And the response status is 500
    And the application logged the error "broken_disk"
    And the web security US0378331005 has the category Bonds
    When I open the securities page
    Then the category form of US0378331005 has Bonds selected

  Scenario: A save that cannot be committed shows a failure banner and leaves the app usable
    Given the web security US0378331005 is stored
    And the web security US0378331005 is categorised as Bonds
    And the database cannot commit
    When I save the category Gold for the security US0378331005
    Then the page reports "The category of US0378331005 could not be saved."
    And the response status is 500
    And the application logged the error "FOREIGN KEY constraint failed"
    And the web security US0378331005 has the category Bonds
    When I open the securities page
    Then the category form of US0378331005 has Bonds selected

  Scenario: A category posted without a token is rejected
    Given the web security US0378331005 is stored
    When I save the category Gold for the security US0378331005 without a token
    Then the response is 403
    And the web security US0378331005 has no category
