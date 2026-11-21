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
