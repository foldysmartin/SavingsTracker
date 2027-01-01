Feature: Pages after a save
  A save reaches the overview a moment later. The page that answers a save waits for the overview, so
  that it shows the new figures. After two seconds it gives up and says that the totals are still
  updating.

  Scenario: A new savings account is shown at once
    When I create a savings account named "Follow Savings"
    Then the response status is 200
    And the page is titled "Saver – Follow Savings"
    And the page reports "0.00 SEK"

  Scenario: A new current account is shown at once
    When I create a current account named "Follow Current"
    Then the response status is 200
    And the page is titled "Saver – Follow Current"
    And the page reports "0.00 SEK"

  Scenario: An import shows the new figures
    Given a web account named "Follow Import" exists and its page has been opened
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Insättning;;;1234,50;SEK;;
      """
    Then the page reports "Imported 1 transactions."
    And the page reports "1,234.50 SEK"

  Scenario: A manual entry shows the new figures
    Given a web account named "Follow Manual"
    When I add a transaction to "Follow Manual"
      | kind    | date       | amount |
      | Deposit | 2025-09-01 | 432.10 |
    Then the page reports "Transaction added."
    And the page reports "432.10 SEK"

  Scenario: Setting the cash shows the new figure
    Given a current account named "Follow Cash"
    When I set the cash of "Follow Cash" to 750.75
    Then the page reports "Cash updated."
    And the page reports "750.75 SEK"

  Scenario: A savings account the overview does not follow is saved and the accounts list is shown
    # Own database: its failing subscriber would receive the messages of other tests.
    Given a database of its own
    And a subscriber of created savings accounts fails
    When I create a savings account named "Behind Savings"
    Then the response status is 200
    And the page is titled "SavingsTracker"
    And the page reports "Saved. Totals are still updating; reload to see them."
    And the application logged the error "The overview of Saver – Behind Savings did not reach version 1 in time; its version is none."
    And an error was logged about the account "Behind Savings"
    And the account "Behind Savings" is stored
    And only the SavingsAccountCreated message is set aside

  Scenario: A current account the overview does not follow is saved and the accounts list is shown
    # Own database: its failing subscriber would receive the messages of other tests.
    Given a database of its own
    And a subscriber of created current accounts fails
    When I create a current account named "Behind Current"
    Then the response status is 200
    And the page is titled "SavingsTracker"
    And the page reports "Saved. Totals are still updating; reload to see them."
    And the application logged the error "The overview of Saver – Behind Current did not reach version 1 in time; its version is none."
    And an error was logged about the account "Behind Current"
    And the account "Behind Current" is stored
    And only the CurrentAccountCreated message is set aside

  Scenario: An import the overview does not follow is saved
    # Own database: its failing subscriber would receive the messages of other tests.
    Given a database of its own
    And a web account named "Behind Import" exists and its page has been opened
    And a subscriber of written transactions fails
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Insättning;;;1234,50;SEK;;
      """
    Then the response status is 200
    And the page reports "Saved. Totals are still updating; reload to see them."
    And the page does not report "Imported 1 transactions."
    And the application logged the error "The overview of Saver – Behind Import did not reach version 2 in time; its version is 1."
    And the web account "Behind Import" has 1 stored transaction
    And only the TransactionsWritten message is set aside

  Scenario: A manual entry the overview does not follow is saved
    # Own database: its failing subscriber would receive the messages of other tests.
    Given a database of its own
    And a web account named "Behind Manual"
    And a subscriber of written transactions fails
    When I add a transaction to "Behind Manual"
      | kind    | date       | amount |
      | Deposit | 2025-09-01 | 432.10 |
    Then the response status is 200
    And the page reports "Saved. Totals are still updating; reload to see them."
    And the application logged the error "The overview of Saver – Behind Manual did not reach version 2 in time; its version is 1."
    And the web account "Behind Manual" has 1 stored transaction

  Scenario: Cash the overview does not follow is saved
    # Own database: its failing subscriber would receive the messages of other tests.
    Given a database of its own
    And a current account named "Behind Cash"
    And a subscriber of cash updates fails
    When I set the cash of "Behind Cash" to 750.75
    Then the response status is 200
    And the page reports "Saved. Totals are still updating; reload to see them."
    And the page reports "0.00 SEK"
    And the application logged the error "The overview of Saver – Behind Cash did not reach version 2 in time; its version is 1."
    And the stored cash of "Behind Cash" is 750.75
    And only the CashUpdate message is set aside

  # The overview has version 1 until the account's next write, so a wait would end in the notice.
  Scenario: An import containing only duplicates does not wait for the overview
    Given a web account named "Follow Duplicates" exists and its page has been opened
    And the web account has a deposit of 1000.00 on 2025-08-29
    And the overview holds no version of "Follow Duplicates"
    When I post the CSV file
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Insättning;;;1000;SEK;;
      """
    Then the response status is 200
    And the page reports "No new transactions."
    And the page does not report "Saved. Totals are still updating; reload to see them."

  Scenario: Messages are delivered again after the delivery broke down
    # Own database: the breakdown stops the messages of every test.
    Given a database of its own
    And a web account named "Follow Breakdown"
    When the delivery of messages breaks down after a deposit of 432.10 and is repaired
    Then the web account "Follow Breakdown" has cash 432.10
