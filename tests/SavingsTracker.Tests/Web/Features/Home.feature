Feature: Home page
  The home page is served by the F# Giraffe host.

  Scenario: The home page renders
    When I open the home page
    Then the page is titled "SavingsTracker"

  Scenario: The home page shows the stored position
    Given the broker has a deposit of 40000.00 on 2025-08-29
    And the broker has a buy of ISIN IE00B77D4428 on 2025-09-01 for cost 3622.46
    When I open the home page
    Then the page shows cash "36,377.54 SEK"
    And the page shows a security row for "IE00B77D4428"

  Scenario: Importing a file renders the count
    Given the home page has been opened
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;;IE00B77D4428
      2025-08-29;Insättning;;;40000;SEK;;
      """
    Then the page reports "Imported 2 transactions."

  Scenario: A parse failure renders its reasons
    Given the home page has been opened
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-16;Swap;1;10,00;-10,00;SEK;;IE00B77D4428
      """
    Then the page reports "Import failed."
    And the page reports "Line 2"

  Scenario: The home page copy is English
    When I open the home page
    Then the page reports "Cash:"
    And the page reports "No securities yet."
    And the page does not report "Kassa"

  Scenario: Money uses an invariant two-decimal format
    Given the broker has a deposit of 1234.50 on 2025-08-29
    When I open the home page
    Then the page reports "1,234.50 SEK"

  Scenario: An unattachable ADR fee is reported in English
    Given the home page has been opened
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-11-16;ADR-avgift;3;0,01;-0,30;SEK;;US1104481072
      """
    Then the page reports "Import failed."
    And the page reports "ADR fee without a dividend for US1104481072 on 2026-11-16"
