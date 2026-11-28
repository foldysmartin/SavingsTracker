Feature: Import is scoped to one broker
  An import writes only to the broker whose page posted it, and a broker exists only once a
  transaction has been stored.

  Scenario: Importing into a new broker creates it
    When I import the CSV into "Scoped New Broker"
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Insättning;;;1000;SEK;;
      """
    Then the page reports "Imported 1 transactions."
    When I open the brokers list
    Then the page reports "Scoped New Broker"

  Scenario: The same CSV into two brokers stays independent
    When I import the CSV into "Scoped First Broker"
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Insättning;;;1000;SEK;;
      """
    And I import the CSV into "Scoped Second Broker"
      """
      Datum;Typ av transaktion;Antal;Kurs;Belopp;Transaktionsvaluta;Courtage;ISIN
      2025-08-29;Insättning;;;1000;SEK;;
      """
    Then the web broker "Scoped First Broker" has cash 1000.00
    And the web broker "Scoped Second Broker" has cash 1000.00

  Scenario: Importing nothing into a new broker does not create it
    When I import an empty file into "Scoped Ghost Broker"
    Then the page reports "No transactions were imported, so the broker was not created."
    When I open the brokers list
    Then the page does not report "Scoped Ghost Broker"

  Scenario: Importing nothing into an existing broker says so
    Given a web broker named "Scoped Existing Broker"
    And the web broker has a deposit of 1000.00 on 2025-09-01
    When I import an empty file into "Scoped Existing Broker"
    Then the page reports "No new transactions."
