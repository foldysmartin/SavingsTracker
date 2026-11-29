Feature: Overselling
  An account can never hold a negative number of shares: a sell may not take more shares than the
  account currently owns, and the whole write is refused when one does.

  Scenario: A sell without a matching buy is refused
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-04-17;Sälj;-14;34,70;4428,84;SEK;;US29446M1027
      """
    When I import the file
    Then the import fails with an oversell of 14 shares of US29446M1027
    And no transactions are stored

  Scenario: A sell larger than the position is refused
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;;IE00B77D4428
      2025-08-15;Sälj;-10;50,00;500,00;SEK;;IE00B77D4428
      """
    When I import the file
    Then the import fails with an oversell of 2 shares of IE00B77D4428
    And no transactions are stored

  Scenario: Selling exactly what is owned is allowed
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;;IE00B77D4428
      2025-08-15;Sälj;-8;50,00;400,00;SEK;;IE00B77D4428
      """
    When I import the file
    Then the import reports 2 inserted
    And the security IE00B77D4428 has owned 0, cost 3622.46 and sold 400.00

  Scenario: A buy replays against an existing position before a sell
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;;IE00B77D4428
      """
    When I import the file
    Then the import reports 1 inserted
    When a second import of
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-15;Sälj;-8;50,00;400,00;SEK;;IE00B77D4428
      """
    Then the import reports 1 inserted
    And the security IE00B77D4428 has owned 0, cost 3622.46 and sold 400.00
