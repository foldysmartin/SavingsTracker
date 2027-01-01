Feature: Home page
  The home page lists the users, creates accounts and shows the allocation.

  Scenario: Without users the page says how to start
    # Own database: the shared one holds the users of other tests.
    Given a database of its own
    When I open the home page
    Then the page reports "No accounts yet. Create one to get started."

  Scenario: The users are listed by name instead of their accounts
    Given a savings account named "Erik / Hidden At Home"
    And a current account named "Anna / Hidden At Home"
    And a savings account named "Anna / Also Hidden At Home"
    When I open the home page
    Then the home page lists the users Anna, Erik
    And the page does not report "No accounts yet."
    And the page does not report "Hidden At Home"
    And the page does not report "Total value"
    When I follow the link "Anna"
    Then the page is titled "Anna"

  Scenario: The home page renders
    Given a web account named "Home Page Account"
    And the web account has a deposit of 100.00 on 2025-09-01
    When I open the home page
    Then the page is titled "SavingsTracker"
    And the page reports "Saver"
    And the page reports "New account"

  Scenario: Importing a file renders the count
    Given a web account named "Avanza" exists and its page has been opened
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;8;45,25;-3622,46;SEK;;IE00B77D4428
      2025-08-29;Insättning;;;40000;SEK;;
      """
    Then the response status is 200
    And the page reports "Imported 2 transactions."

  Scenario: A file that starts with a byte order mark is imported
    Given a web account named "Marked Import" exists and its page has been opened
    When I import the CSV with a byte order mark into "Marked Import"
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Insättning;;;40000;SEK;;
      """
    Then the response status is 200
    And the page reports "Imported 1 transactions."

  Scenario: A parse failure renders its reasons
    Given a web account named "Avanza" exists and its page has been opened
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-16;Swap;1;10,00;-10,00;SEK;;IE00B77D4428
      """
    Then the response status is 400
    And the page reports "Import failed."
    And the page reports "Line 2"


  Scenario: An unattachable ADR fee is reported in English
    Given a web account named "Avanza" exists and its page has been opened
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-11-16;ADR-avgift;3;0,01;-0,30;SEK;;US1104481072
      """
    Then the response status is 400
    And the page reports "Import failed."
    And the page reports "ADR fee without a dividend for US1104481072 on 2026-11-16"

  Scenario: More than two redemption rows on one day are reported in English
    Given a web account named "Avanza" exists and its page has been opened
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2026-03-24;Inlösen;;22;220,00;SEK;;US87901J1051
      2026-03-24;Inlösen;-10;22;;SEK;;US87901J1051
      2026-03-24;Inlösen;;22;220,00;SEK;;US87901J1051
      2026-03-24;Inlösen;-10;22;;SEK;;US87901J1051
      """
    Then the response status is 400
    And the page reports "Import failed."
    And the page reports "Line 4: US87901J1051 has more than two redemption rows on 2026-03-24, so they must be entered by hand."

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
    Then the response status is 400
    And the page reports "Import failed."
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
    Then the response status is 500
    And the page reports "The security US88160R1014 could not be resolved: the service answered 503."

  Scenario: A sell of more shares than the account holds is a conflict
    Given a web account named "Oversold Import" exists and its page has been opened
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Köp;2;10,00;-20,00;SEK;;IE00B77D4428
      2025-07-16;Sälj;-5;10,00;50,00;SEK;;IE00B77D4428
      """
    Then the response status is 409
    And the page reports "Import failed."
    And the page reports "The sell of IE00B77D4428 takes 3 more shares than the account holds (2)."
    And the web account "Oversold Import" has no transactions

  Scenario: A currency the account does not hold is a conflict
    Given a web account named "Currency Import" exists and its page has been opened
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-07-15;Insättning;;;1000;SEK;;
      2025-07-16;Insättning;;;1000;USD;;
      """
    Then the response status is 409
    And the page reports "Import failed."
    And the page reports "Currencies do not match."
    And the web account "Currency Import" has no transactions

  Scenario: An import whose message cannot be stored is a failed save and stores nothing
    # Own database: its broken storage would fail the saves of other tests.
    Given a database of its own
    And a web account named "Unsent Import" exists and its page has been opened
    And no TransactionsWritten message can be stored
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Insättning;;;1000;SEK;;
      """
    Then the response status is 500
    And the page reports "Import failed."
    And the page reports "The import could not be saved."
    And the application logged the error "The message TransactionsWritten could not be stored:"
    And the web account "Unsent Import" has no transactions

  Scenario: An import the database cannot write is a failed save and leaves the app usable
    # Own database: its broken storage would fail the saves of other tests.
    Given a database of its own
    And a web account named "Unwritten Import" exists and its page has been opened
    And the database cannot write transactions
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Insättning;;;1000;SEK;;
      """
    Then the response status is 500
    And the page reports "Import failed."
    And the page reports "The import could not be saved."
    And the application logged the error "broken_disk"
    And an error was logged about the account "Unwritten Import"
    And the web account "Unwritten Import" has no transactions
    When the database works again
    And I add a transaction to "Unwritten Import"
      | kind    | date       | amount  |
      | Deposit | 2025-08-29 | 1000.00 |
    Then the response status is 200
    And the web account "Unwritten Import" has cash 1000.00

  Scenario: An empty tracker shows the five categories at zero and the total
    # Own database: the allocation adds up the accounts of every test.
    Given a database of its own
    When I open the home page
    Then the page reports "Allocation (SEK)"
    And the allocation lists the rows Stocks, Bonds, Gold, CTA, Cash, Total
    And the row "Stocks" shows "0.00" under "Value"
    And the row "Stocks" shows "0.0 %" under "Share"
    And the row "Cash" shows "0.00" under "Value"
    And the row "Total" shows "0.00" under "Value"
    And the row "Total" shows "0.0 %" under "Share"

  Scenario: Values and shares show in category order
    # Own database: the allocation adds up the accounts of every test.
    Given a database of its own
    And the quote for US0378331005 changes to 250.00
    And a web account named "Allocation Home"
    And the web account has a deposit of 100.00 on 2025-09-01
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 30.00
    And the web security US0378331005 is categorised as Stocks
    When I open the home page
    Then the allocation lists the rows Stocks, Bonds, Gold, CTA, Cash, Total
    And the row "Stocks" shows "250.00" under "Value"
    And the row "Stocks" shows "78.1 %" under "Share"
    And the row "Bonds" shows "0.00" under "Value"
    And the row "Cash" shows "70.00" under "Value"
    And the row "Cash" shows "21.9 %" under "Share"
    And the row "Total" shows "320.00" under "Value"
    And the row "Total" shows "100.0 %" under "Share"

  Scenario: An uncategorised holding shows its row before the total
    # Own database: the allocation adds up the accounts of every test.
    Given a database of its own
    And the quote for US0378331005 changes to 250.00
    And a web account named "Allocation Uncategorised"
    And the web account has a deposit of 100.00 on 2025-09-01
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 30.00
    When I open the home page
    Then the allocation lists the rows Stocks, Bonds, Gold, CTA, Cash, Uncategorised, Total
    And the row "Uncategorised" shows "250.00" under "Value"
    And the row "Uncategorised" shows "78.1 %" under "Share"
    And the row "Stocks" shows "0.00" under "Value"

  Scenario: Categorising a security on the securities page moves its value on the home page
    # Own database: the allocation adds up the accounts of every test.
    Given a database of its own
    And the quote for US0378331005 changes to 250.00
    And a web account named "Allocation Moves"
    And the web account has a deposit of 100.00 on 2025-09-01
    And the web account has a buy of ISIN US0378331005 on 2025-09-02 for cost 30.00
    When I save the category Gold for the security US0378331005
    And I open the home page
    Then the allocation lists the rows Stocks, Bonds, Gold, CTA, Cash, Total
    And the row "Gold" shows "250.00" under "Value"
    And the row "Gold" shows "78.1 %" under "Share"

  Scenario: Accounts in several currencies still show the allocation in SEK
    # Own database: exchange rates revalue the accounts of every test.
    Given a database of its own
    And the web rates have been refreshed
    And a web account named "Krona Cash"
    And the web account has a deposit of 100.00 on 2025-09-01
    When I create a current account in the currency "USD" named "Dollar Cash"
    And I set the cash of "Dollar Cash" to 10.00
    And I open the home page
    Then the allocation lists the rows Stocks, Bonds, Gold, CTA, Cash, Total
    And the Cash value of the allocation is more than 100.00
