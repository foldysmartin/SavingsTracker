Feature: Home page
  The home page lists the accounts and accepts an export upload.

  Scenario: The home page renders
    Given a web account named "Home Page Account"
    And the web account has a deposit of 100.00 on 2025-09-01
    When I open the home page
    Then the page is titled "SavingsTracker"
    And the page reports "Account"
    And the page reports "Securities"

  Scenario: Importing a file renders the count
    Given a web account named "Avanza" exists and its page has been opened
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;;IE00B77D4428
      2025-08-29;Insättning;;;40000;SEK;;
      """
    Then the page reports "Imported 2 transactions."

  Scenario: A parse failure renders its reasons
    Given a web account named "Avanza" exists and its page has been opened
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-16;Swap;1;10,00;-10,00;SEK;;IE00B77D4428
      """
    Then the page reports "Import failed."
    And the page reports "Line 2"


  Scenario: An unattachable ADR fee is reported in English
    Given a web account named "Avanza" exists and its page has been opened
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-11-16;ADR-avgift;3;0,01;-0,30;SEK;;US1104481072
      """
    Then the page reports "Import failed."
    And the page reports "ADR fee without a dividend for US1104481072 on 2026-11-16"

  Scenario: An import names every security that cannot be resolved
    Given a web account named "Unresolved Import" exists and its page has been opened
    And the security US88160R1014 cannot be found
    And the security US5949181045 cannot be found
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;;US88160R1014
      2025-07-16;Köp;3;45,25;-135,75;SEK;;US5949181045
      """
    Then the page reports "Import failed."
    And the page reports "The security US88160R1014 could not be resolved: no listing was found for it."
    And the page reports "The security US5949181045 could not be resolved: no listing was found for it."

  Scenario: An import reports a failing listing service
    Given a web account named "Unreachable Import" exists and its page has been opened
    And the securities services answer 503
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;;US88160R1014
      """
    Then the page reports "The security US88160R1014 could not be resolved: the service answered 503."
