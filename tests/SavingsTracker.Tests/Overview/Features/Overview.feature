Feature: Broker overview
  The overview reports cash and holdings from the transactions that were accepted.

  Scenario: Cash is the sum of the file's amounts
    Given a fresh database
    When I import the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;;IE00B77D4428
      2025-08-29;Insättning;;;40000;SEK;;
      """
    Then the import reports 2 inserted
    And the overview cash is 36377.54

  Scenario: A repeated import does not change the cash
    Given a fresh database
    When I import the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;;IE00B77D4428
      """
    Then the import reports 1 inserted
    When I import the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;;IE00B77D4428
      """
    Then the import reports 0 inserted
    And the overview cash is -3622.46

  Scenario: Lending interest reduces the cash
    Given a fresh database
    When I import the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Utlåningsränta;;;-0,40;SEK;;
      """
    Then the import reports 1 inserted
    And the overview cash is -0.40

  Scenario: A sale nets against a buy and keeps both totals
    Given a fresh database
    When I import the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;10;10,00;-100,00;SEK;;IE00B77D4428
      2025-08-15;Sälj;-4;20,00;80,00;SEK;;IE00B77D4428
      """
    Then the import reports 2 inserted
    And the security IE00B77D4428 has owned 6, cost 100.00 and sold 80.00
    And the overview cash is -20.00

  Scenario: Selling everything keeps the row with nothing owned
    Given a fresh database
    When I import the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;10;10,00;-100,00;SEK;;IE00B77D4428
      2025-08-15;Sälj;-10;20,00;200,00;SEK;;IE00B77D4428
      """
    Then the import reports 2 inserted
    And the security IE00B77D4428 has owned 0, cost 100.00 and sold 200.00

  Scenario: Dividends are reported net of tax and ADR fee
    Given a fresh database
    When I import the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-10-29;Utdelning;6;0,33;19,47;SEK;;US20030N1019
      2025-10-29;Utländsk källskatt;6;;-2,92;SEK;;US20030N1019
      2025-10-30;ADR-avgift;6;0,0053;-0,30;SEK;;US20030N1019
      """
    Then the import reports 1 inserted
    And the security US20030N1019 has dividends 16.25
    And the overview cash is 16.25

  Scenario: A tax-only dividend still reports its net amount
    Given a fresh database
    When I import the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-10-29;Utländsk källskatt;6;;-2,92;SEK;;US20030N1019
      """
    Then the import reports 1 inserted
    And the security US20030N1019 has dividends -2.92
    And the security US20030N1019 has owned 0, cost 0.00 and sold 0.00

  Scenario: Two buys of one security accumulate
    Given a fresh database
    When I import the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;10;10,00;-100,00;SEK;;IE00B77D4428
      2025-07-16;Köp;5;12,00;-60,00;SEK;;IE00B77D4428
      """
    Then the import reports 2 inserted
    And the security IE00B77D4428 has owned 15, cost 160.00 and sold 0.00
