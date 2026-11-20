Feature: AVANZA transaction import
  Transactions are parsed from the broker's semicolon-delimited export and stored.

  Scenario: A buy row becomes a buy transaction
    Given a fresh database
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;9,98;IE00B77D4428
      """
    When I import the file
    Then the import reports 1 inserted
    And there is one buy of ISIN IE00B77D4428 on 2025-07-15
    And it has quantity 8, price 45.25, cost 3622.46 and fee 9.98

  Scenario: A header-only file imports nothing
    Given a fresh database
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      """
    When I import the file
    Then the import reports 0 inserted
    And no transactions are stored
