Feature: Account overview
  The overview reports cash and holdings from the transactions that were accepted.

  Scenario: Cash is the sum of the file's amounts
    Given a fresh account
    When I import the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;;IE00B77D4428
      2025-08-29;Insättning;;;40000;SEK;;
      """
    Then the import reports 2 inserted
    And the overview cash is 36377.54

  Scenario: A repeated import does not change the cash
    Given a fresh account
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
    Given a fresh account
    When I import the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Utlåningsränta;;;-0,40;SEK;;
      """
    Then the import reports 1 inserted
    And the overview cash is -0.40

  Scenario: A sale nets against a buy and keeps both totals
    Given a fresh account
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
    Given a fresh account
    When I import the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;10;10,00;-100,00;SEK;;IE00B77D4428
      2025-08-15;Sälj;-10;20,00;200,00;SEK;;IE00B77D4428
      """
    Then the import reports 2 inserted
    And the security IE00B77D4428 has owned 0, cost 100.00 and sold 200.00

  Scenario: Dividends are reported net of tax and ADR fee
    Given a fresh account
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
    Given a fresh account
    When I import the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-10-29;Utländsk källskatt;6;;-2,92;SEK;;US20030N1019
      """
    Then the import reports 1 inserted
    And the security US20030N1019 has dividends -2.92
    And the security US20030N1019 has owned 0, cost 0.00 and sold 0.00

  Scenario: Two buys of one security accumulate
    Given a fresh account
    When I import the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;10;10,00;-100,00;SEK;;IE00B77D4428
      2025-07-16;Köp;5;12,00;-60,00;SEK;;IE00B77D4428
      """
    Then the import reports 2 inserted
    And the security IE00B77D4428 has owned 15, cost 160.00 and sold 0.00

  Scenario: A position is named and valued at the latest price
    Given a valuation account in SEK
    And the valuation security IE00B77D4428 is quoted at 100 SEK
    When the valuation account buys 10 of IE00B77D4428
    Then the position IE00B77D4428 is named "IE00B77D4428 NAME"
    And the position IE00B77D4428 is worth 1000.00 SEK locally and 1000.00 SEK to the account

  Scenario: A fully sold position is worth nothing
    Given a valuation account in SEK
    And the valuation security IE00B77D4428 is quoted at 100 SEK
    When the valuation account buys 10 of IE00B77D4428
    And the valuation account sells 10 of IE00B77D4428
    Then the position IE00B77D4428 is worth 0.00 SEK locally and 0.00 SEK to the account

  Scenario: A held security without a quote is worth nothing
    Given a valuation account in SEK
    And the valuation security IE00B77D4428 has no quote
    When the valuation account buys 10 of IE00B77D4428
    Then the position IE00B77D4428 is named "IE00B77D4428 NAME"
    And the position IE00B77D4428 is worth 0.00 SEK locally and 0.00 SEK to the account

  Scenario: A position in a security that is not stored is refused
    Given a valuation account in SEK
    When the overview is given a buy of the unstored security IE00B77D4428
    Then the overview refuses the unstored security IE00B77D4428

  Scenario: The first security that is not stored is the one reported
    Given a valuation account in SEK
    When the overview is given buys of the unstored securities US0378331005 and IE00B77D4428
    Then the overview refuses the unstored security US0378331005

  Scenario: The first currency that is not the account's is the one reported
    Given a valuation account in SEK
    When the overview is given deposits in SEK, EUR and USD
    Then the overview refuses EUR because the account is in SEK

  Scenario: An account the overview has not seen is in the currency of its first transaction
    When the overview is given deposits in EUR, EUR and USD
    Then the overview refuses USD because the account is in EUR

  Scenario: A savings account is stored with the kind existing databases hold
    Given a valuation account in SEK
    Then the valuation account is stored with the kind "savings"

  Scenario: A database that still has the unused price date column keeps working
    Given a valuation database whose positions have a price date column
    And a valuation account in SEK
    And the valuation security IE00B77D4428 is quoted at 100 SEK
    When the valuation account buys 10 of IE00B77D4428
    And the price of IE00B77D4428 is refreshed to 120 the next day
    Then the position IE00B77D4428 is worth 1200.00 SEK locally and 1200.00 SEK to the account

  Scenario: A position in another currency is converted to the account currency
    Given a valuation account in SEK
    And the valuation rates are refreshed with USD 1.10 and SEK 11.00 to the euro
    And the valuation security US0378331005 is quoted at 100 USD
    When the valuation account buys 10 of US0378331005
    Then the position US0378331005 is worth 1000.00 USD locally and 10000.00 SEK to the account
    And the account value of US0378331005 is the stored SEK rates' conversion of its local value

  Scenario: An import before any rate refresh is converted at the default rates
    Given a valuation account in SEK
    And the valuation security US0378331005 is quoted at 100 USD
    When the valuation account buys 10 of US0378331005
    Then the position US0378331005 is worth 1000.00 USD locally and 10000.00 SEK to the account

  Scenario: A changed price revalues every account holding the security
    Given a valuation account in SEK
    And a second valuation account in SEK
    And the valuation security IE00B77D4428 is quoted at 100 SEK
    When the valuation account buys 10 of IE00B77D4428
    And the second valuation account buys 3 of IE00B77D4428
    And the price of IE00B77D4428 is refreshed to 120 the next day
    Then the position IE00B77D4428 is worth 1200.00 SEK locally and 1200.00 SEK to the account
    And the second account's position IE00B77D4428 is worth 360.00 SEK

  Scenario: A changed price in another currency revalues both sides
    Given a valuation account in SEK
    And the valuation rates are refreshed with USD 1.10 and SEK 11.00 to the euro
    And the valuation security US0378331005 is quoted at 100 USD
    When the valuation account buys 10 of US0378331005
    And the price of US0378331005 is refreshed to 120 the next day
    Then the position US0378331005 is worth 1200.00 USD locally and 12000.00 SEK to the account

  Scenario: A new price for a security nobody holds changes nothing
    Given a valuation account in SEK
    And the valuation security IE00B77D4428 is quoted at 100 SEK
    When the valuation account buys 10 of IE00B77D4428
    And a new price of 50 SEK is published for US0378331005
    Then the position IE00B77D4428 is worth 1000.00 SEK locally and 1000.00 SEK to the account
    And the valuation account holds 1 position

  Scenario: A new price for a sold position leaves it worth nothing
    Given a valuation account in SEK
    And the valuation security US0378331005 has no quote
    When the valuation account buys 10 of US0378331005
    And the valuation account sells 10 of US0378331005
    And a new price of 120 USD is published for US0378331005
    Then the position US0378331005 is worth 0.00 USD locally and 0.00 SEK to the account

  Scenario: New exchange rates revalue the positions in other currencies
    Given a valuation account in SEK
    And the valuation rates are refreshed with USD 1.10 and SEK 11.00 to the euro
    And the valuation security US0378331005 is quoted at 100 USD
    And the valuation security IE00B77D4428 is quoted at 100 SEK
    When the valuation account buys 10 of US0378331005
    And the valuation account buys 10 of IE00B77D4428
    And a later rate refresh quotes USD 1.10 and SEK 12.10 to the euro
    Then the position US0378331005 is worth 1000.00 USD locally and 11000.00 SEK to the account
    And the position IE00B77D4428 is worth 1000.00 SEK locally and 1000.00 SEK to the account

  Scenario: New exchange rates are read once per account currency
    Given a valuation account in SEK
    And a second valuation account in EUR
    And the valuation rates are refreshed with USD 1.10 and SEK 11.00 to the euro
    And the valuation security US0378331005 is quoted at 100 USD
    And the valuation security IE00B77D4428 is quoted at 100 USD
    When the valuation account buys 10 of US0378331005
    And the valuation account buys 10 of IE00B77D4428
    And the second valuation account buys 11 of US0378331005
    And a later rate refresh quotes USD 2.00 and SEK 11.00 to the euro
    Then the exchange rates were read 2 times by the last rate refresh
    And the position US0378331005 is worth 1000.00 USD locally and 5500.00 SEK to the account
    And the position IE00B77D4428 is worth 1000.00 USD locally and 5500.00 SEK to the account
    And the second account's position US0378331005 is worth 550.00 EUR

  Scenario: A buy and sell above the 32-bit minor unit range keep exact totals
    Given a fresh account
    When I import the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;1;25000000,00;-25000000,00;SEK;;IE00B77D4428
      2025-08-15;Sälj;-1;25000000,00;25000000,00;SEK;;IE00B77D4428
      """
    Then the import reports 2 inserted
    And the security IE00B77D4428 has owned 0, cost 25000000.00 and sold 25000000.00
    And the overview cash is 0.00

  Scenario: Dividends above the 32-bit minor unit range keep exact totals
    Given a fresh account
    When I import the CSV
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-10-29;Utdelning;1;30000000,00;30000000,00;SEK;;US20030N1019
      """
    Then the import reports 1 inserted
    And the security US20030N1019 has dividends 30000000.00
    And the overview cash is 30000000.00

  Scenario: A price change revalues several positions with one lookup of the exchange rates
    Given a valuation account in SEK
    And a second valuation account in SEK
    And the valuation rates are refreshed with USD 1.10 and SEK 11.00 to the euro
    And the valuation security US0378331005 is quoted at 100 USD
    When the valuation account buys 10 of US0378331005
    And the second valuation account buys 5 of US0378331005
    And a new price of 120 USD is published for US0378331005
    Then the exchange rates were read 1 time by the last price publication
    And the position US0378331005 is worth 1200.00 USD locally and 12000.00 SEK to the account
    And the second account's position US0378331005 is worth 6000.00 SEK

  Scenario: A new price in the currency of the account reads no exchange rates
    Given a valuation account in USD
    And the valuation security US0378331005 is quoted at 100 USD
    When the valuation account buys 10 of US0378331005
    And a new price of 120 USD is published for US0378331005
    Then the position US0378331005 is worth 1200.00 USD locally and 1200.00 USD to the account
    And the exchange rates were read 0 times by the last price publication
