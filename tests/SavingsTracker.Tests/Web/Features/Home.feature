Feature: Home page
  The home page lists the brokers and accepts an export upload.

  Scenario: The home page renders
    Given a web broker named "Home Page Broker"
    And the web broker has a deposit of 100.00 on 2025-09-01
    When I open the home page
    Then the page is titled "SavingsTracker"
    And the page reports "New broker"
    And the page reports "Broker"
    And the page reports "Securities"

  Scenario: Importing a file renders the count
    Given a web broker named "Avanza" exists and its page has been opened
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;;IE00B77D4428
      2025-08-29;Insättning;;;40000;SEK;;
      """
    Then the page reports "Imported 2 transactions."

  Scenario: A parse failure renders its reasons
    Given a web broker named "Avanza" exists and its page has been opened
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-16;Swap;1;10,00;-10,00;SEK;;IE00B77D4428
      """
    Then the page reports "Import failed."
    And the page reports "Line 2"


  Scenario: An unattachable ADR fee is reported in English
    Given a web broker named "Avanza" exists and its page has been opened
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-11-16;ADR-avgift;3;0,01;-0,30;SEK;;US1104481072
      """
    Then the page reports "Import failed."
    And the page reports "ADR fee without a dividend for US1104481072 on 2026-11-16"
