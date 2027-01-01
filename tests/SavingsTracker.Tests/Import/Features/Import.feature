Feature: AVANZA transaction import
  Transactions are parsed from the broker's semicolon-delimited export and stored.

  Scenario: A buy row becomes a buy transaction
    Given a fresh account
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
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      """
    When I import the file
    Then the import reports 0 inserted
    And no transactions are stored

  Scenario: An unknown transaction type names its line
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;9,98;IE00B77D4428
      2025-07-16;Swap;1;10,00;-10,00;SEK;;IE00B77D4428
      """
    When I import the file
    Then the import fails with a parse error on line 3
    And the reason names "Swap"
    And no transactions are stored

  Scenario: An unparseable number names its column
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8x;45,25;-3622,46;SEK;9,98;IE00B77D4428
      """
    When I import the file
    Then the import fails with a parse error on line 2
    And the reason names "not a number"
    And no transactions are stored

  Scenario: A malformed ISIN names its column
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;9,98;IE00B77
      """
    When I import the file
    Then the import fails with a parse error on line 2
    And the reason names "ISIN"
    And no transactions are stored

  Scenario: An unsupported currency names the value
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;NOK;9,98;IE00B77D4428
      """
    When I import the file
    Then the import fails with a parse error on line 2
    And the reason names "NOK"
    And no transactions are stored

  Scenario: A missing required header names the column
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;IE00B77D4428
      """
    When I import the file
    Then the import fails with a parse error on line 1
    And the reason names "Courtage"
    And no transactions are stored

  Scenario: Every failing row is reported
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-16;Swap;1;10,00;-10,00;SEK;;IE00B77D4428
      2025-07-17;Köp;nope;10,00;-10,00;SEK;;IE00B77D4428
      """
    When I import the file
    Then the import fails with 2 parse errors
    And the parse errors are on lines 2 and 3

  Scenario: Two buys of one security on one day merge
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;9,98;IE00B77D4428
      2025-07-15;Köp;3;45,25;-1300,00;SEK;9,98;IE00B77D4428
      """
    When I import the file
    Then the import reports 1 inserted
    And there is one buy of ISIN IE00B77D4428 on 2025-07-15
    And it has quantity 11, price 45.25, cost 4922.46 and fee 19.96

  Scenario: Two deposits on one day merge
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-06;Insättning;;;1500;SEK;;
      2026-03-06;Insättning;;;2000;SEK;;
      """
    When I import the file
    Then the import reports 1 inserted
    And there is one deposit of 3500 on 2026-03-06

  Scenario: Buys on different days stay separate
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;9,98;IE00B77D4428
      2025-07-16;Köp;3;45,25;-1300,00;SEK;9,98;IE00B77D4428
      """
    When I import the file
    Then the import reports 2 inserted

  Scenario: Buys of different securities on one day stay separate
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;9,98;IE00B77D4428
      2025-07-15;Köp;3;100,00;-300,00;SEK;9,98;IE00B1FZS913
      """
    When I import the file
    Then the import reports 2 inserted

  Scenario: The merged price is the volume-weighted average
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;2;10,00;-20,00;SEK;;IE00B77D4428
      2025-07-15;Köp;2;20,00;-40,00;SEK;;IE00B77D4428
      2025-07-15;Köp;1;60,00;-60,00;SEK;;IE00B77D4428
      """
    When I import the file
    Then there is one buy of ISIN IE00B77D4428 on 2025-07-15
    And it has quantity 5, price 24.000000 and cost 120.00

  Scenario: The merged price rounds half away from zero to six places
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;1;1,0000005;-1,00;SEK;;IE00B77D4428
      2025-07-15;Köp;1;1,0000005;-1,00;SEK;;IE00B77D4428
      """
    When I import the file
    Then there is one buy of ISIN IE00B77D4428 on 2025-07-15
    And it has quantity 2, price 1.000001 and cost 2.00

  Scenario: Tax folds into its dividend without adding shares
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-10-29;Utdelning;6;0,33;19,47;SEK;;US20030N1019
      2025-10-29;Utländsk källskatt;6;;-2,92;SEK;;US20030N1019
      """
    When I import the file
    Then the import reports 1 inserted
    And there is one dividend of ISIN US20030N1019 on 2025-10-29
    And it has quantity 6, amount 19.47, tax 2.92 and adr fee 0.00

  Scenario: A tax-only group is a dividend with no shares and no amount
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-10-29;Utländsk källskatt;6;;-2,92;SEK;;US20030N1019
      """
    When I import the file
    Then the import reports 1 inserted
    And there is one dividend of ISIN US20030N1019 on 2025-10-29
    And it has quantity 0, amount 0.00, tax 2.92 and adr fee 0.00

  Scenario: An ADR fee on the dividend's own day folds into it
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-10-29;Utdelning;6;0,33;19,47;SEK;;US20030N1019
      2025-10-29;ADR-avgift;6;0,0053;-0,97;SEK;;US20030N1019
      """
    When I import the file
    Then the import reports 1 inserted
    And there is one dividend of ISIN US20030N1019 on 2025-10-29
    And it has quantity 6, amount 19.47, tax 0.00 and adr fee 0.97

  Scenario: An ADR fee on a later day folds into the earlier dividend
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-11-13;Utdelning;3;0,818066;24,58;SEK;;US1104481072
      2026-11-16;ADR-avgift;3;0,01;-0,30;SEK;;US1104481072
      """
    When I import the file
    Then the import reports 1 inserted
    And there is one dividend of ISIN US1104481072 on 2026-11-13
    And it has quantity 3, amount 24.58, tax 0.00 and adr fee 0.30

  Scenario: A later ADR fee attaches to the most recent earlier dividend
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-05-13;Utdelning;3;0,834024;23,29;SEK;;US1104481072
      2026-08-20;Utdelning;3;0,829981;23,57;SEK;;US1104481072
      2026-08-21;ADR-avgift;3;0,01;-0,28;SEK;;US1104481072
      """
    When I import the file
    Then the import reports 2 inserted
    And the dividend on 2026-08-20 has an adr fee of 0.28

  Scenario: An ADR fee is not attached to a later dividend
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-11-16;ADR-avgift;3;0,01;-0,30;SEK;;US1104481072
      2026-11-20;Utdelning;3;0,818066;24,58;SEK;;US1104481072
      """
    When I import the file
    Then the import fails with an unattachable adr fee for ISIN US1104481072 on 2026-11-16
    And no transactions are stored

  Scenario: The two rows of a redemption merge into one sell
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-20;Köp;10;20,00;-200,00;SEK;;US87901J1051
      2026-03-24;Inlösen;;22;2044,01;SEK;;US87901J1051
      2026-03-24;Inlösen;-10;22;;SEK;;US87901J1051
      """
    When I import the file
    Then the import reports 2 inserted
    And there is one sell of ISIN US87901J1051 on 2026-03-24
    And the sell has quantity 10, price 22.00 and proceeds 2044.01

  Scenario: Redemption rows that disagree on price fail the import
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-24;Inlösen;;22;2044,01;SEK;;US87901J1051
      2026-03-24;Inlösen;-10;22,5;;SEK;;US87901J1051
      """
    When I import the file
    Then the import fails with a redemption disagreement on Kurs
    And no transactions are stored

  Scenario: Redemption rows that fill in different fields merge
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-20;Köp;10;20,00;-200,00;SEK;;US87901J1051
      2026-03-24;Inlösen;;;2044,01;SEK;;US87901J1051
      2026-03-24;Inlösen;-10;22;;SEK;5,00;US87901J1051
      """
    When I import the file
    Then the import reports 2 inserted
    And the sell has quantity 10, price 22.00 and proceeds 2044.01
    And the sell has a fee of 5.00

  Scenario: A quantity on both redemption rows is counted once
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-20;Köp;20;20,00;-400,00;SEK;;US87901J1051
      2026-03-24;Inlösen;-10;22;220,00;SEK;;US87901J1051
      2026-03-24;Inlösen;-10;22;;SEK;;US87901J1051
      """
    When I import the file
    Then the import reports 2 inserted
    And the sell has quantity 10, price 22.00 and proceeds 220.00

  Scenario: An amount on both redemption rows is counted once
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-20;Köp;20;20,00;-400,00;SEK;;US87901J1051
      2026-03-24;Inlösen;;22;220,00;SEK;;US87901J1051
      2026-03-24;Inlösen;-10;22;220,00;SEK;;US87901J1051
      """
    When I import the file
    Then the import reports 2 inserted
    And the sell has quantity 10, price 22.00 and proceeds 220.00

  Scenario: A fee on both redemption rows is counted once
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-20;Köp;20;20,00;-400,00;SEK;;US87901J1051
      2026-03-24;Inlösen;;22;220,00;SEK;5,00;US87901J1051
      2026-03-24;Inlösen;-10;22;;SEK;5,00;US87901J1051
      """
    When I import the file
    Then the import reports 2 inserted
    And the sell has quantity 10, price 22.00 and proceeds 220.00
    And the sell has a fee of 5.00

  Scenario: Redemption rows with the same amount in different currencies are refused
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-20;Köp;20;20,00;-400,00;SEK;;US87901J1051
      2026-03-24;Inlösen;;22;220,00;SEK;;US87901J1051
      2026-03-24;Inlösen;-10;22;220,00;EUR;;US87901J1051
      """
    When I import the file
    Then the import fails because the account holds SEK and not EUR
    And no transactions are stored

  Scenario: Two equal sells of one day are both counted
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-20;Köp;20;20,00;-400,00;SEK;;US87901J1051
      2026-03-24;Sälj;-10;22;220,00;SEK;5,00;US87901J1051
      2026-03-24;Sälj;-10;22;220,00;SEK;5,00;US87901J1051
      """
    When I import the file
    Then the import reports 2 inserted
    And it has quantity 20, price 22.00, proceeds 440.00 and fee 10.00

  Scenario: An amount written in two formats on the redemption rows is counted once
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-20;Köp;20;20,00;-400,00;SEK;;US87901J1051
      2026-03-24;Inlösen;;22;220;SEK;;US87901J1051
      2026-03-24;Inlösen;-10;22;220,00;SEK;;US87901J1051
      """
    When I import the file
    Then the import reports 2 inserted
    And the sell has quantity 10, price 22.00 and proceeds 220.00

  Scenario: A price written in two formats on the redemption rows is one price
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-20;Köp;20;20,00;-400,00;SEK;;US87901J1051
      2026-03-24;Inlösen;;22;220,00;SEK;;US87901J1051
      2026-03-24;Inlösen;-10;22,00;;SEK;;US87901J1051
      """
    When I import the file
    Then the import reports 2 inserted
    And the sell has quantity 10, price 22.00 and proceeds 220.00

  Scenario: A fee written in two formats on the redemption rows is counted once
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-20;Köp;20;20,00;-400,00;SEK;;US87901J1051
      2026-03-24;Inlösen;;22;220,00;SEK;5;US87901J1051
      2026-03-24;Inlösen;-10;22;;SEK;5,00;US87901J1051
      """
    When I import the file
    Then the import reports 2 inserted
    And the sell has quantity 10, price 22.00 and proceeds 220.00
    And the sell has a fee of 5.00

  Scenario: Different amounts in different formats on the redemption rows are refused
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-20;Köp;20;20,00;-400,00;SEK;;US87901J1051
      2026-03-24;Inlösen;;22;220;SEK;;US87901J1051
      2026-03-24;Inlösen;-10;22;220,01;SEK;;US87901J1051
      """
    When I import the file
    Then the import fails with a redemption disagreement on Belopp
    And no transactions are stored

  Scenario: Four redemption rows of one security on one day are refused
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-20;Köp;20;20,00;-400,00;SEK;;US87901J1051
      2026-03-24;Inlösen;;22;220,00;SEK;;US87901J1051
      2026-03-24;Inlösen;-10;22;;SEK;;US87901J1051
      2026-03-24;Inlösen;;22;220,00;SEK;;US87901J1051
      2026-03-24;Inlösen;-10;22;;SEK;;US87901J1051
      """
    When I import the file
    Then the parse errors are on lines 5
    And the reason names "US87901J1051 has more than two redemption rows on 2026-03-24"
    And no transactions are stored

  Scenario: Three redemption rows that disagree are refused for their number
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-20;Köp;20;20,00;-400,00;SEK;;US87901J1051
      2026-03-24;Inlösen;;22;220,00;SEK;;US87901J1051
      2026-03-24;Inlösen;-10;22;;SEK;;US87901J1051
      2026-03-24;Inlösen;-12;22;;SEK;;US87901J1051
      """
    When I import the file
    Then the parse errors are on lines 5
    And the reason names "US87901J1051 has more than two redemption rows on 2026-03-24"
    And no transactions are stored

  Scenario: A redemption on a single row is one sell
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-20;Köp;20;20,00;-400,00;SEK;;US87901J1051
      2026-03-24;Inlösen;-10;22;220,00;SEK;;US87901J1051
      """
    When I import the file
    Then the import reports 2 inserted
    And the sell has quantity 10, price 22.00 and proceeds 220.00

  Scenario: Two securities redeemed on the same day are both imported
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-20;Köp;20;20,00;-400,00;SEK;;US87901J1051
      2026-03-20;Köp;20;20,00;-400,00;SEK;;US29446M1027
      2026-03-24;Inlösen;;22;220,00;SEK;;US87901J1051
      2026-03-24;Inlösen;-10;22;;SEK;;US87901J1051
      2026-03-24;Inlösen;;22;220,00;SEK;;US29446M1027
      2026-03-24;Inlösen;-10;22;;SEK;;US29446M1027
      """
    When I import the file
    Then the import reports 4 inserted

  Scenario: One security redeemed on two days is imported twice
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-20;Köp;20;20,00;-400,00;SEK;;US87901J1051
      2026-03-24;Inlösen;;22;220,00;SEK;;US87901J1051
      2026-03-24;Inlösen;-10;22;;SEK;;US87901J1051
      2026-03-25;Inlösen;;22;220,00;SEK;;US87901J1051
      2026-03-25;Inlösen;-10;22;;SEK;;US87901J1051
      """
    When I import the file
    Then the import reports 3 inserted

  Scenario: A redemption row without a currency takes it from the other row
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-20;Köp;10;20,00;-200,00;SEK;;US87901J1051
      2026-03-24;Inlösen;;22;2044,01;SEK;;US87901J1051
      2026-03-24;Inlösen;-10;22;;;;US87901J1051
      """
    When I import the file
    Then the import reports 2 inserted
    And the sell has quantity 10, price 22.00 and proceeds 2044.01

  Scenario: A blank currency is taken from the first row that has one
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-24;Köp;1;10,00;-10,00;;;US87901J1051
      2026-03-24;Köp;1;10,00;-10,00;SEK;;US87901J1051
      2026-03-24;Köp;1;10,00;-10,00;USD;;US87901J1051
      """
    When I import the file
    Then the import fails because the account holds SEK and not USD
    And no transactions are stored

  Scenario: A blank currency is not taken from a row of another kind, date or security
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-24;Sälj;-1;20,00;20,00;SEK;;US87901J1051
      2026-03-23;Köp;1;20,00;-20,00;SEK;;US87901J1051
      2026-03-24;Köp;1;20,00;-20,00;SEK;;IE00B77D4428
      2026-03-24;Köp;1;20,00;-20,00;;;US87901J1051
      """
    When I import the file
    Then the parse errors are on lines 5
    And no transactions are stored

  Scenario: Redemption rows that disagree on quantity fail the import
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-24;Inlösen;-10;22;2044,01;SEK;;US87901J1051
      2026-03-24;Inlösen;-12;22;;SEK;;US87901J1051
      """
    When I import the file
    Then the import fails with a redemption disagreement on Antal
    And no transactions are stored

  Scenario: Redemption rows that disagree on amount fail the import
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-24;Inlösen;-10;22;2044,01;SEK;;US87901J1051
      2026-03-24;Inlösen;;22;2000,00;SEK;;US87901J1051
      """
    When I import the file
    Then the import fails with a redemption disagreement on Belopp
    And no transactions are stored

  Scenario: Redemption rows that disagree on fee fail the import
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-24;Inlösen;-10;22;2044,01;SEK;5,00;US87901J1051
      2026-03-24;Inlösen;;22;;SEK;6,00;US87901J1051
      """
    When I import the file
    Then the import fails with a redemption disagreement on Courtage
    And no transactions are stored

  Scenario: Deposits on different days stay separate
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-02-27;Insättning;;;2000;SEK;;
      2026-03-06;Insättning;;;1500;SEK;;
      """
    When I import the file
    Then the import reports 2 inserted

  Scenario: A deposit and a lending interest on one day stay separate
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Insättning;;;40000;SEK;;
      2025-08-29;Utlåningsränta;;;-0,40;SEK;;
      """
    When I import the file
    Then the import reports 2 inserted
    And there is one deposit of 40000 on 2025-08-29
    And there is one lending interest stored

  Scenario: Importing the same file twice inserts nothing the second time
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;9,98;IE00B77D4428
      2025-08-29;Insättning;;;40000;SEK;;
      """
    When I import the file
    Then the import reports 2 inserted
    When I import the file again
    Then the import reports 0 inserted
    And the account version is 3
    And there are 2 stored transactions

  Scenario: An overlapping file inserts only the new groups
    Given a fresh account
    When I import the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;;IE00B77D4428
      2025-08-29;Insättning;;;40000;SEK;;
      """
    Then the import reports 2 inserted
    When I import the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Insättning;;;40000;SEK;;
      2025-09-30;Utlåningsränta;;;-0,28;SEK;;
      """
    Then the import reports 1 inserted
    And there are 3 stored transactions

  Scenario: The merged price rounds down below the midpoint
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;1;1,0000004;-1,00;SEK;;IE00B77D4428
      2025-07-15;Köp;1;1,0000004;-1,00;SEK;;IE00B77D4428
      """
    When I import the file
    Then there is one buy of ISIN IE00B77D4428 on 2025-07-15
    And it has quantity 2, price 1.000000 and cost 2.00

  Scenario: A dividend and a lending interest on one day stay separate
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Utdelning;10;2,50;25,00;SEK;;IE00B77D4428
      2025-08-29;Utlåningsränta;;;-0,40;SEK;;
      """
    When I import the file
    Then the import reports 2 inserted
    And there is one dividend and one lending interest stored

  Scenario: Lending interest on different days stays separate
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Utlåningsränta;;;-0,40;SEK;;
      2025-09-30;Utlåningsränta;;;-0,28;SEK;;
      """
    When I import the file
    Then the import reports 2 inserted

  Scenario: A row with too few fields is an error
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25
      """
    When I import the file
    Then the import fails with a parse error on line 2
    And the reason names "fewer fields"
    And no transactions are stored

  Scenario: A sell row is stored with positive quantity and proceeds
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-04-16;Köp;14;30,00;-420,00;SEK;;US29446M1027
      2026-04-17;Sälj;-14;34,70;4428,84;SEK;11,06;US29446M1027
      """
    When I import the file
    Then there is one sell of ISIN US29446M1027 on 2026-04-17
    And it has quantity 14, price 34.70, proceeds 4428.84 and fee 11.06

  Scenario: Each security an import names is fetched once
    # Own database: other tests store securities, and this scenario needs them not stored yet.
    Given a database of its own
    And a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;;US02079K3059
      2025-07-16;Köp;3;45,25;-135,75;SEK;;US02079K3059
      2025-08-29;Utdelning;6;0,33;19,47;SEK;;US30303M1027
      2025-08-29;Insättning;;;40000;SEK;;
      """
    When I import the file
    Then the import reports 4 inserted
    And the last import fetched only US02079K3059 and US30303M1027

  Scenario: Importing a file again asks the services nothing
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;;US67066G1040
      """
    When I import the file
    And I import the file again
    Then the last import made no requests

  Scenario: One security that cannot be resolved stops the whole import
    # Own database: other tests store securities, and this scenario needs them not stored yet.
    Given a database of its own
    And a fresh account
    And the listing service does not know US88160R1014
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;;SE0000108656
      2025-07-16;Köp;3;45,25;-135,75;SEK;;US88160R1014
      2025-08-29;Insättning;;;40000;SEK;;
      """
    When I import the file
    Then the import reports only that US88160R1014 could not be resolved
    And no transactions are stored
    And the security SE0000108656 is stored
    And the security US88160R1014 is not stored
    When the listing service now knows US88160R1014
    And I import the file again
    Then the import reports 3 inserted
    And the last import fetched only US88160R1014

  Scenario: A security without a quote is stored and imported
    Given a fresh account
    And the quote service has no price for NL0010273215
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;;NL0010273215
      """
    When I import the file
    Then the import reports 1 inserted
    And the security NL0010273215 is stored without a quote

  Scenario: An export in another currency than the account is refused and stores nothing
    Given a fresh account
    When I import the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Insättning;;;1000;EUR;;
      """
    Then the import fails because the account holds SEK and not EUR
    And no transactions are stored

  Scenario: A dividend whose tax is in another currency is refused and stores nothing
    Given a fresh account
    When I import the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Utdelning;10;1;10;SEK;;IE00B77D4428
      2025-07-15;Utländsk källskatt;10;1;-1;EUR;;IE00B77D4428
      """
    Then the import fails because the account holds SEK and not EUR
    And no transactions are stored

  Scenario: Every missing required header is named
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta
      2025-07-15;Köp;8;45,25;-3622,46;SEK
      """
    When I import the file
    Then the import fails with a parse error on line 1
    And the reason names "Courtage, ISIN"

  Scenario: A trade without an ISIN is an error
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;9,98;
      """
    When I import the file
    Then the import fails with a parse error on line 2
    And the reason names "ISIN is required"
    And no transactions are stored

  Scenario: A file with CRLF line endings and a blank line names the failing line
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;9,98;IE00B77D4428

      2025-07-16;Swap;1;10,00;-10,00;SEK;;IE00B77D4428
      """
    When I import the file with CRLF line endings
    Then the import fails with 1 parse errors
    And the import fails with a parse error on line 4
    And the reason names "Swap"

  Scenario: A file with CR line endings and a blank line names the failing line
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;9,98;IE00B77D4428

      2025-07-16;Swap;1;10,00;-10,00;SEK;;IE00B77D4428
      """
    When I import the file with CR line endings
    Then the import fails with 1 parse errors
    And the import fails with a parse error on line 4
    And the reason names "Swap"

  Scenario: Two sells of one security on one day merge
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-04-16;Köp;14;30,00;-420,00;SEK;;US29446M1027
      2026-04-17;Sälj;-10;30,00;300,00;SEK;5,00;US29446M1027
      2026-04-17;Sälj;-4;37,00;148,00;SEK;6,00;US29446M1027
      """
    When I import the file
    Then the import reports 2 inserted
    And it has quantity 14, price 32.00, proceeds 448.00 and fee 11.00

  Scenario: A sell listed before the buy of the same day is stored after it
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-04-17;Sälj;-14;34,70;485,80;SEK;;US29446M1027
      2026-04-17;Köp;14;30,00;-420,00;SEK;;US29446M1027
      """
    When I import the file
    Then the import reports 2 inserted
    And there is one sell of ISIN US29446M1027 on 2026-04-17

  Scenario: Redemption rows that disagree on several fields name the first
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-24;Inlösen;-10;22;2044,01;SEK;;US87901J1051
      2026-03-24;Inlösen;-12;22,5;;SEK;;US87901J1051
      """
    When I import the file
    Then the import fails with a redemption disagreement on Antal

  Scenario: An ADR fee is not attached to the dividend of another security
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-05-13;Utdelning;3;0,834024;23,29;SEK;;US1104481072
      2026-08-20;Utdelning;6;0,33;19,47;SEK;;US20030N1019
      2026-08-20;ADR-avgift;3;0,01;-0,28;SEK;;US1104481072
      """
    When I import the file
    Then the import reports 2 inserted
    And the dividend on 2026-05-13 has an adr fee of 0.28
    And the dividend on 2026-08-20 has an adr fee of 0.00

  Scenario: An account that was never created is named with its user
    Given an account that was never created
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Insättning;;;1000;SEK;;
      """
    When I import the file into it
    Then the import reports that the user's account has not been created

  Scenario: Redemption rows in different currencies are refused
    Given a fresh account
    And the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-20;Köp;10;20,00;-200,00;SEK;;US87901J1051
      2026-03-24;Inlösen;;22;2044,01;SEK;;US87901J1051
      2026-03-24;Inlösen;-10;22;;EUR;;US87901J1051
      """
    When I import the file
    Then the import fails because the account holds SEK and not EUR
    And no transactions are stored
