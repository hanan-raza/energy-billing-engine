# energy-billing-engine

> C# billing engine for energy customers with Oracle and SQL Server support, traceable invoice calculation trees, and dynamic tariff comparison.

![CI](https://github.com/hanan-raza/energy-billing-engine/actions/workflows/ci.yml/badge.svg)

Bills electricity customers from meter readings or 15-minute values, explains every amount as a calculation tree, prints PDF invoices, cancels them by credit note (Storno), and compares fixed with dynamic tariffs: the same code and the same results on SQL Server and Oracle.

---

## Problem

Calculating an energy invoice is deceptively complex: tariffs change mid-period, contracts start on arbitrary dates requiring pro-rata splitting, network fees and levies are layered on top of the energy price, and VAT applies at different rates. When customers dispute their bill, a billing system must show every input value, every formula, and every intermediate result — not just a final number.

Money adds its own traps. Energy prices have more than two decimals (0.324517 EUR/kWh), invoices are rounded to cents, and the printed lines must add up to the printed total. A database column with too few decimal places rounds silently, so a stored invoice can stop multiplying out to its own amounts without anyone noticing.

This engine implements billing for electricity customers: from consumption to a printable invoice, with a full calculation trace exposed via API, and golden-master tests that lock in correctness against both SQL Server and Oracle.

---

## Features

- Domain model: `Customer`, `Contract` (one supply contract per market location at a time), `Tariff` with base price, energy price and time-of-use bands (e.g. a night rate across midnight), `Levy` rates with validity, `BillingPeriod`, `Invoice`, `InvoiceLine`
- `Money` value object: `decimal` + ISO 4217 currency, refuses to mix currencies, commercial rounding to cents
- Precision rules shared by domain and database: prices 6 decimals, quantities 5, amounts 2; values with more places are refused instead of silently rounded
- Pro-rata period splitter: a billing period is split at every tariff change (a change on the 15th gives days 1–14 and 15–31), with exact Europe/Berlin start and end instants for each part
- Levy calculator: one itemised line per levy type (network fee, concession fee, electricity tax, CHP and offshore surcharges); when a rate changes inside the period, the consumption is shared out by days and still adds up to the metered kWh exactly
- VAT engine: rate per contract (19 % standard or 7 % reduced, configurable), computed once on the net total and rounded commercially; credit notes round symmetrically
- Billing service: bills a contract for a period and saves the invoice. It splits at tariff changes, prices base price and energy per part, adds the levies and VAT. It works from two meter readings (consumption shared out by days) or from the 15-minute values of [meter-data-service](https://github.com/hanan-raza/meter-data-service), each priced in its time-of-use band; incomplete interval data is refused
- Contract tariff history (price changes from a given day), billing clipped to the contract's supply days, double billing refused, invoice numbers from a database sequence
- Calculation tree per invoice line ("explain my bill"): every amount traced to its prices, readings and days, stored as JSON with the line
- REST API: bill a contract (`POST /api/billing/invoices`), read an invoice, and "explain my bill" (`GET /api/billing/invoices/{id}/explain`), with problem details for refusals
- PDF invoices (QuestPDF, community licence): issuer, recipient, supply data, line table, totals and VAT breakdown; long invoices continue on the next page with the table header repeated. `GET /api/billing/invoices/{id}/pdf`
- SQL Server and Oracle, selected by configuration, each with its own EF Core migrations (`Money` and `BillingPeriod` as complex types)
- Cancellation (Storno): an issued invoice is never edited; `POST /cancel` issues a credit note with every line reversed, and the period can be billed again
- Dynamic tariff (§41a EnWG): energy at the hourly day-ahead spot price plus a fixed markup, from 15-minute values. The invoice shows the kWh at their volume-weighted average spot price and the markup as two lines, both explained down to the spot cost per day. Spot prices come from a deterministic synthetic generator (base, daily shape, seeded variation; configuration section `SpotPrices`) behind an `ISpotPriceSource` port
- Tariff comparison: what a customer's period cost on their fixed tariffs versus a dynamic tariff, from the same 15-minute values; gross totals, saving and percentage, in total and per contract. `GET /api/billing/customers/{id}/tariff-comparison`
- Golden-master tests: three fixed billing scenarios compared with committed invoice snapshots, identical on SQL Server and Oracle
- Integration tests against both databases in real containers (Testcontainers)

---

## Innovation

**Explain my bill.** Every invoice line stores the calculation behind its amount as a tree: inputs → formula → result, down to the prices, meter readings and days it started from. `Invoice.Explain()` joins them into one tree whose root is the gross total, and `GET /api/billing/invoices/{id}/explain` returns it as JSON. This is the first billing question a customer asks: "where does 156.00 EUR come from?"

```text
Invoice R-0000000001, gross total = 156.00 EUR [Net total + VAT]
  Net total = 131.09 EUR [Sum of the net line amounts]
    Base price Basic, 2030-03-01 to 2030-03-31 = 10.19 EUR [Days × Base price per day, rounded to cents]
      Days 2030-03-01 to 2030-03-31 = 31 days
      Base price per day, Basic = 0.328767 EUR/day [Base price per year ÷ Days per year, rounded to 6 decimals]
        Base price per year, Basic = 120 EUR/year
        Days per year = 365 days
    Energy Basic, 2030-03-01 to 2030-03-31 = 93.00 EUR [Consumption × Energy price, rounded to cents]
      Consumption 2030-03-01 to 2030-03-31 = 310 kWh [End reading − Start reading]
        Start reading 2030-03-01 00:00 = 1000 kWh
        End reading 2030-03-31 24:00 = 1310 kWh
      Energy price, Basic = 0.30 EUR/kWh
    Network fee, 2030-03-01 to 2030-03-31 = 27.90 EUR [...]
  VAT 19 % = 24.91 EUR [Net total × VAT rate 19 %, rounded to cents]
```

(Formulas shortened here; the stored ones name their inputs in full.) The tree cannot drift from the bill: a line refuses a tree whose quantity or price differs from the value it bills, and the tests check that every line's tree ends in its amount. Shares by days show both running totals, so the cumulative rounding can be recomputed by hand.

**Fixed or dynamic? Priced, not estimated.** Since 2025 every German supplier must offer a dynamic tariff, and customers ask whether it would pay off for them. The comparison answers with their own measured 15-minute values: it prices the period twice through the same code that writes invoices, once on the contract's fixed tariffs (split at price changes) and once on the dynamic tariff, with the same levies and VAT. The fixed total is exactly what the invoice says, so the saving is the tariff difference alone, to the cent:

```json
{
  "periodStart": "2047-06-03", "periodEnd": "2047-06-03", "dynamicTariff": "Dynamic", "currency": "EUR",
  "fixedTotal": 11.53, "dynamicTotal": 9.25, "saving": 2.28, "savingPercent": 19.77,
  "contracts": [ { "contractNumber": "V-2001", "fixedTariffs": [ "Basic" ], "consumptionKwh": 24, "fixedTotal": 11.53, "dynamicTotal": 9.25, "...": "..." } ]
}
```

---

## Architecture

```mermaid
graph TD
    Client[HTTP client] -->|REST| ApiLayer

    subgraph ApiLayer[Api]
        IC[InvoicesController<br/>bill, read, PDF, cancel]
        EC[ExplainController<br/>explain my bill]
        TC[TariffComparisonController]
        CC[CustomersController<br/>customers, contracts]
    end

    subgraph AppLayer[Application]
        BS[BillingService<br/>BillAsync, CancelAsync, CompareTariffsAsync]
        DT[DynamicTariffCalculator]
        P1[[IBillingStore]]
        P2[[IMeterDataSource]]
        P3[[ISpotPriceSource]]
        P4[[IInvoicePdfRenderer]]
    end

    subgraph DomainLayer[Domain, no dependencies]
        D1[Customer, Contract, Tariff, Levy]
        D2[PeriodSplitter, ProRata, LevyCalculator, VatEngine]
        D3[Invoice, InvoiceLine, CalculationNode]
        D4[Money, BillingPeriod, Precision, GermanCalendar]
    end

    subgraph InfraLayer[Infrastructure]
        EF[EfBillingStore<br/>BillingDbContext]
        MC[MeterDataServiceClient]
        SP[SyntheticSpotPriceSource]
        PDF[InvoicePdfRenderer<br/>QuestPDF]
    end

    IC --> BS
    TC --> BS
    IC --> P4
    EC --> P1
    CC --> P1
    BS --> DT
    BS --> P1
    BS --> P2
    BS --> P3
    BS --> D2
    BS --> D3
    D2 --> D1
    D2 --> D4
    D3 --> D4

    P1 -. implemented by .-> EF
    P2 -. implemented by .-> MC
    P3 -. implemented by .-> SP
    P4 -. implemented by .-> PDF

    EF -->|BillingEngine:Database| SQL[(SQL Server)]
    EF -->|BillingEngine:Database| ORA[(Oracle)]
    M1[Migrations.SqlServer] -.-> SQL
    M2[Migrations.Oracle] -.-> ORA
    MC -->|15-minute values, HTTP| MDS[meter-data-service]
```

- **Domain** holds the rules and has no dependencies. A contract needs a valid MaLo-ID, and two contracts can't supply the same market location at once. Time-of-use bands can't overlap. An invoice period must overlap the contract, and every line amount is quantity × unit price, rounded to cents once. The pro-rata splitter, levy calculator and VAT engine are pure functions of these types, and every invoice line carries its `CalculationNode` tree.
- **Application** holds the `BillingService` with its three use cases (bill, cancel, compare tariffs), the `DynamicTariffCalculator`, and four ports:
  - `IBillingStore`: persistence.
  - `IMeterDataSource`: the 15-minute values.
  - `ISpotPriceSource`: day-ahead prices.
  - `IInvoicePdfRenderer`: PDF output.

  The comparison prices drafts through the same code as `BillAsync` and never saves them.
- **Infrastructure** implements the ports:
  - The EF Core store on SQL Server or Oracle. `UseBillingStore` is the one place that picks the provider, and `Precision` is the single source for decimal places in both the domain checks and the column definitions.
  - The meter-data-service HTTP client, which fetches in 31-day chunks.
  - The deterministic synthetic spot prices.
  - The QuestPDF renderer.
- **Migrations.SqlServer / Migrations.Oracle** hold each provider's migrations. Migrations are provider-specific SQL, so one set cannot serve both databases.
- **Api** wires everything from configuration and exposes the REST endpoints. `BillingException` becomes 422 with the business reason, and status conflicts become 409. The explain endpoint reads the stored tree from the store and never calls the billing service, so an old invoice is explained exactly as it was billed.

**Billing pipeline:**
1. `PeriodSplitter` splits the period pro rata at every tariff change.
2. Consumption comes from two readings, or from 15-minute values priced per time-of-use band or at the spot price.
3. Base price and energy lines are created for each part.
4. `LevyCalculator` adds the levy lines.
5. The VAT line is added on the net total.
6. A number is drawn from a sequence and the invoice is saved.

Every line is created with its calculation tree.

**Other flows:**
- **Cancel:** creates a credit note that mirrors every line and frees the period for a corrected invoice.
- **PDF:** rendered on request from the saved invoice.

---

## Quick Start

SQL Server (the default):

```bash
docker compose --profile sqlserver up -d
dotnet tool restore
dotnet dotnet-ef database update --project src/EnergyBillingEngine.Migrations.SqlServer --startup-project src/EnergyBillingEngine.Api
```

This creates the `EnergyBilling` database with all tables. The development connection string is in `src/EnergyBillingEngine.Api/appsettings.Development.json` and matches `docker-compose.yml`.

Oracle (the first start of the container takes a few minutes):

```bash
docker compose --profile oracle up -d
export BillingEngine__Database=Oracle
export ConnectionStrings__Billing="User Id=billing;Password=Billing_Dev_2026!;Data Source=localhost:1521/FREEPDB1"
dotnet dotnet-ef database update --project src/EnergyBillingEngine.Migrations.Oracle --startup-project src/EnergyBillingEngine.Api
```

In PowerShell, set the two variables with `$env:BillingEngine__Database = "Oracle"` and `$env:ConnectionStrings__Billing = "..."`. Both databases can run side by side: `docker compose --profile sqlserver --profile oracle up -d`. The tests don't need these containers, because Testcontainers starts its own.

The API reads the same two settings, plus `MeterDataService:BaseUrl` (default `http://localhost:5227/`) for interval billing. Start it with `dotnet run --project src/EnergyBillingEngine.Api` (http://localhost:5063). Customers and contracts can be read over the API, but not yet created: for now they are created in the database (the integration tests show how).

| Method | Path | What it does |
|--------|------|--------------|
| `POST` | `/api/billing/invoices` | Bills a contract for a period and saves the invoice (201 + `Location`; 422 with the reason if it cannot be billed) |
| `GET` | `/api/billing/invoices/{id}` | The invoice with totals and lines |
| `GET` | `/api/billing/invoices/{id}/explain` | "Explain my bill": the calculation tree (409 for invoices created before trees were recorded) |
| `GET` | `/api/billing/invoices/{id}/pdf` | The invoice as an A4 PDF, named after the invoice number (409 for invoices without a VAT line) |
| `POST` | `/api/billing/invoices/{id}/cancel` | Cancels an issued invoice (Storno) and returns the credit note (201 + `Location`; 409 if already cancelled, a draft or itself a credit note) |
| `GET` | `/api/billing/customers` | All customers by name, with their market locations, the number of contracts and how many supply today (German calendar day) |
| `GET` | `/api/billing/customers/{id}` | One customer (404 if unknown) |
| `GET` | `/api/billing/customers/{id}/contracts` | The customer's contracts in start order: dates, active today, the tariff in effect today and its type, VAT rate (404 if unknown; an empty list for a customer without contracts) |
| `GET` | `/api/billing/customers/{id}/tariff-comparison?periodStart=&periodEnd=&dynamicTariffId=` | Fixed vs. dynamic tariff gross totals, saving (positive = dynamic cheaper) and percentage; saves nothing (404 unknown customer; 422 if the tariff is not dynamic, the contract is dynamic already or data is missing) |

A rendered invoice (one month, price change on the 16th, five levies):

![Sample invoice PDF](docs/samples/invoice-sample.png)

```bash
# Meter-reading billing; leave both readings out to bill the 15-minute values from meter-data-service
curl -s -X POST http://localhost:5063/api/billing/invoices -H "Content-Type: application/json" \
  -d '{"contractNumber":"V-2001","from":"2033-03-01","to":"2033-03-31","startReadingKwh":1000,"endReadingKwh":1310}'

curl -s http://localhost:5063/api/billing/invoices/{id}/explain
```

```json
{
  "label": "Invoice R-0000000001, gross total", "result": 156.00, "unit": "EUR", "formula": "Net total + VAT",
  "inputs": [
    { "label": "Net total", "result": 131.09, "unit": "EUR", "formula": "Sum of the net line amounts", "inputs": [ "..." ] },
    { "label": "VAT 19 %", "result": 24.91, "unit": "EUR", "formula": "Net total × VAT rate 19 %, rounded half away from zero to cents", "inputs": [ "..." ] }
  ]
}
```

Every node has the same shape; plain inputs (prices, readings, days) have no `formula` and no `inputs`. The OpenAPI document is at `/openapi/v1.json` in Development.

---

## Domain Glossary

Every German term in the code's XML comments is listed here, grouped by topic.

| German | English | Explanation |
|--------|---------|-------------|
| **Parties and contracts** | | |
| Lieferant | Supplier | The company that sells the energy and issues the invoice; printed as issuer on the PDF |
| Endkunde / Letztverbraucher | End customer | The person or company that is supplied and invoiced |
| Kundennummer | Customer number | The supplier's business key for a customer; unique |
| Liefervertrag | Supply contract | Contract to supply one market location; its tariff can change over time |
| Vertragsnummer | Contract number | Business key of a contract, used in the API (`V-2001`) |
| Marktlokation (MaLo) / Marktlokations-ID | Market location / MaLo-ID | Where energy is billed; 11-digit ID with check digit |
| Lieferbeginn / Lieferende | Start / end of supply | First and last day a contract supplies the market location |
| Kündigung / Auszug / Lieferantenwechsel | Termination / move-out / change of supplier | The usual reasons a contract ends; billing is clipped to the supplied days |
| **Tariffs and prices** | | |
| Stromtarif | Electricity tariff | A named price sheet: base price, energy price, optional time-of-use bands |
| Tarifart | Tariff type | Fixed price or dynamic |
| Festpreistarif | Fixed-price tariff | One energy price per kWh (optionally per time-of-use band) for the whole validity |
| Grundpreis | Base price / standing charge | Fixed amount per year, independent of consumption, billed pro rata per day |
| Arbeitspreis | Energy price | Price per kWh consumed |
| Hochtarif / Niedertarif (HT/NT), Zeitzone | Peak / off-peak rate, time-of-use band | Hours of the day with their own energy price, e.g. a night rate across midnight |
| Preisanpassung / Tarifwechsel | Price change / tariff change | A new tariff for a contract from a given day; the billing period is split there |
| Dynamischer Stromtarif | Dynamic tariff | Energy price follows the exchange price hour by hour; suppliers must offer one (§41a EnWG) |
| Day-Ahead-Börsenstrompreis | Day-ahead spot price | Price per MWh for each hour of the next day, set by the power exchange auction; can be negative |
| Aufschlag | Markup | The supplier's fixed price per kWh on top of the spot price |
| Tarifvergleich | Tariff comparison | The same consumption priced under two tariffs, to show which is cheaper |
| **Levies, fees and taxes** | | |
| Umlage / Abgabe / Entgelt | Levy / charge / fee | Statutory amounts per kWh added to the energy price, each shown as its own line |
| Netzentgelt | Network fee | Fee for using the grid, charged by the grid operator (here its energy component) |
| Konzessionsabgabe | Concession (franchise) fee | Fee paid to the municipality for using public roads |
| Stromsteuer | Electricity tax | Tax per kWh |
| KWKG-Umlage | CHP surcharge | Levy funding combined heat and power plants |
| Offshore-Netzumlage | Offshore grid surcharge | Levy funding offshore wind grid connections |
| EEG-Umlage | Renewable energy surcharge | Levy that funded renewable feed-in; zero since 1 July 2022, kept for older periods |
| Umsatzsteuer / Umsatzsteuersatz | VAT / VAT rate | Value added tax on the net total, set per contract |
| Regelsteuersatz / ermäßigter Steuersatz | Standard / reduced rate | 19 % / 7 % |
| **Billing** | | |
| Abrechnungszeitraum | Billing period | The billed calendar days, both ends included |
| Zählerstandsabrechnung | Meter-reading billing | Consumption = end reading − start reading, shared out by days |
| Lastgangabrechnung | Interval billing | Billing from the 15-minute values (load profile) of the market location |
| Verbrauchsabgrenzung | Consumption apportionment | Assigning one reading pair's consumption to the parts of a period, here by days |
| Zeitanteilige Aufteilung | Pro-rata split | Sharing a quantity out by days so the parts add up exactly |
| Kaufmännisches Runden | Commercial rounding | Half away from zero (0.125 → 0.13); what invoices use |
| Jahresverbrauchsabrechnung | Annual consumption invoice | Yearly settlement based on actual consumption vs. advance payments |
| Abschlag | Advance payment | Monthly instalment paid before the annual settlement |
| **Invoices** | | |
| Rechnung / Rechnungsnummer | Invoice / invoice number | The billing document; numbers come from a database sequence (`R-0000000001`) |
| Rechnungsdatum | Invoice date | The German calendar day the invoice was issued |
| Belegart | Document type | Invoice or credit note |
| Rechnungsposition / Positionsnummer | Invoice line / line number | One line: quantity × unit price = amount, numbered from 1 |
| Rechnungsbetrag brutto / Bruttobetrag | Gross total | Net total plus VAT; what the customer pays |
| Rechnungsstatus: Entwurf, gestellt, storniert | Invoice status: draft, issued, cancelled | Only drafts can change; issued invoices are final |
| Storno | Cancellation / reversal | Formal correction of an already-issued invoice |
| Stornorechnung (often called Gutschrift) | Credit note | The cancelling document: every line of the original with the opposite sign |

---

## Testing

```bash
dotnet test                                    # everything; integration tests need Docker
dotnet test --filter Category!=Integration     # unit tests only
dotnet test --filter Database=Oracle           # integration tests of one database
```

Unit tests (336, no database needed):
- `Money`: exact decimal arithmetic, currency mismatch refused, commercial vs. banker's rounding, why invoices round per line (three lines of 0.005 EUR print 0.03, not 0.02)
- `BillingPeriod`: inclusive days, leap years, months with a clock change still count calendar days
- `Tariff`: night band across midnight, adjacent vs. overlapping bands, currency and precision checks
- `Contract`: active days inclusive, no second contract for the same MaLo while one runs, follow-up from the next day
- `PeriodSplitter`: one part without changes; a change on the 15th gives 14 + 17 days; March 2026 has 31 days but 743 hours and October 745; a change on the spring clock-change day starts at local midnight; changes in any order; days without a tariff and two tariffs on one day are refused; 500 generated histories are checked day by day against a simple lookup
- `ProRata`: shares add up to the total exactly (1000 kWh by 31/28/31 days), never negative, checked on 1,000 generated cases
- `LevyCalculator`: 3,500 kWh give exact amounts per levy (sum 497.60 EUR); 23.525 rounds to 23.53; a rate change on 1 January splits the kWh by days; zero rates print no line; gaps and overlapping rates in the configuration are refused
- `VatEngine`: 497.66 EUR net gives 94.56 EUR VAT; 3.50 EUR at 7 % gives 0.25 (banker's rounding would give 0.24); three lines of 0.08 EUR give 0.05 EUR VAT, not 0.06; credit notes; a migration test checks that existing contracts are backfilled with 19 %, not 0 %
- `BillingService` (with in-memory fakes): a month with a price change on the 16th gives exact lines and 169.91 EUR gross; on the 23-hour day 28 of 92 quarter hours get the night price, and on the 25-hour day both 02:00 hours do; interval data follows a tariff change to the quarter hour; a contract starting on the 10th is billed from the 10th; a missing quarter hour is named ("1 of 96 quarter hours are missing, the first at 2030-06-01 13:15 +02:00"); double billing, a banded tariff from readings, unknown contracts and missing levy rates are refused without saving anything
- `MeterDataServiceClient`: 31-day chunks, the real response shape, 404 as a billing error, server errors not hidden
- PDF: the rendered file is read back with PdfPig, so the tests check what is printed: header, recipient (with umlauts), supply data, every line with quantity, unit price and amount, totals and VAT breakdown matching the invoice, a 60-line invoice continuing over pages with the table header repeated, the configured issuer; incomplete invoices are not printed
- Calculation trees: the full tree of a simple invoice compared as an indented outline; every leaf is a plain input and every computed node has a formula; every line tree ends in its amount and the root in the gross total; a share by days shows both running totals; interval quantities name their quarter hours and band; a trace that does not match its line is refused; JSON round trip keeps every digit
- `Invoice` VAT: the VAT line is net total × rate, stays out of the net total, completes the invoice, and cannot be added by hand
- Dynamic tariff: each quarter hour is priced at its hour's spot price (2.40 EUR for 24 kWh at 80/120 EUR/MWh); the total changes by exactly the repriced kWh when a price changes; the same kWh cost more in the evening peak; negative prices; both 02:00 hours of the 25-hour day get their own price; missing or duplicate prices are refused; the average price is rounded to 6 decimals and explained per day. The billing service bills spot energy and markup as two lines, counts the kWh once for levies (9.25 EUR gross for one day), raises the total by 1.20 EUR when prices rise 50 EUR/MWh, bills a fixed-to-dynamic change per part, and refuses a dynamic tariff from a reading pair
- Tariff comparison: one day of 24 kWh, fixed 11.53 vs. dynamic 9.25 EUR gross, saving exactly 2.28 EUR (19.77 %); a dearer dynamic tariff gives a negative saving (−3.43 EUR, −29.75 %); a price change splits the fixed side while the dynamic tariff runs through (23.95 vs. 18.49 EUR); two contracts add up; only supplied days are compared; the fixed total equals the invoice billed afterwards, and comparing saves nothing and draws no invoice number; unknown customer, unknown or fixed comparison tariff, a contract already dynamic, and a period without supply are refused
- Spot price generator: 23/24/25 prices per German day, the same prices for a month alone or within its year, another seed gives other prices, a higher base shifts every hour by exactly that amount, bounds and two decimals, evenings dearer than nights, negative hours with a low base
- `GermanCalendar`: days of 23, 24 and 25 hours, winter and summer offsets, the German date of an instant (22:30 UTC on 31 March is 1 April)
- `Invoice` status and Storno: Draft, then Issued with its date, then Cancelled; only a complete invoice is issued; the credit note reverses every line (quantity negated, same unit price, amount exactly negated, also for half cents) and the totals, keeps the calculation tree of the original down to its inputs, and is dated no earlier than the invoice; drafts, cancelled invoices and credit notes cannot be cancelled; the billing service dates invoices by the German day, frees a cancelled period for a corrected invoice, and draws no number for a refused cancellation
- `Invoice`: line amounts rounded once, net total = sum of printed lines, prices/quantities with too many places refused, period must overlap the contract
- `decimal` only: a reflection check fails if any field, property, parameter or return type in Domain, Application or the spot price generator uses `double`, `float` or `Half`, including inside generics and arrays (a self-test proves it would catch one). The PDF renderer is exempt, because QuestPDF sizes are `float` and it only prints amounts that were already calculated
- Database model, for SQL Server and Oracle: column types (`decimal(18,6)` prices, `decimal(18,2)` amounts, `date`/`DATE` for days, `char(3)` currencies), unique business keys, and a check that each provider's migrations match the model

Integration tests (35 per database, Testcontainers with the same images as `docker-compose.yml`): each test class is written once and runs against both databases. They apply the real migrations, then write with one context and read back with another:
- a customer reads back unchanged, including non-ASCII names
- duplicate customer numbers are refused by the unique index
- a full invoice (tariff with a night band across midnight, contract, lines) reads back with all six price decimals, the dates and the times of day
- the contract active on a given day is found by a date comparison in SQL
- the largest price the columns allow (12 + 6 digits) survives
- the billing service with the real EF store: a month with a price change is billed and saved with 169.91 EUR gross; time-of-use bands of a later tariff are loaded through the history; already billed days are refused by a query on the saved invoices; invoice numbers come from a sequence on both databases
- calculation trees come back from the database unchanged, including a tree of about 4,600 characters (Oracle stores it as NCLOB, not the default NVARCHAR2(2000))
- end to end through the real API (`WebApplicationFactory`): create an invoice with POST, follow `Location`, explain it; the root is the gross total (156.00 EUR) with net total and VAT below, line labels down to the meter readings; no label contains a technical key; plain inputs have no formula; 404 for unknown invoices, 409 for invoices without trees, 400 for bad requests, 422 for unknown contracts and double billing
- PDF download through the API: `application/pdf`, file named after the invoice number, the printed totals read back from the database invoice; 409 for an invoice without its VAT line, 404 as problem details
- Storno through the API: the credit note (201, `Location`) has every line and total negated in the database (net -107.69, VAT -20.46, gross -128.15 EUR), the invoice is `Cancelled`, the credit note reads back and prints as "CREDIT NOTE … Cancels invoice R-…"; a second cancel and cancelling a credit note give 409 and no second credit note; a cancelled period can be billed again; 404 for unknown invoices
- customers and contracts through the API, with the clock at 22:30 UTC on 31 March, which is already 1 April in Germany:
  - The list shows each customer's market locations once and counts as active the contracts that supply on the German day, including one starting on 1 April but not one that ended the year before. A customer without contracts shows zero.
  - Contracts come in start order with their dates and VAT rate. A price change on 1 April already shows as today's tariff.
  - An unknown customer gives 404 for both reads.
- tariff comparison through the API, with customer, contract and tariffs from the database and fixed 15-minute values and spot prices: the JSON has both totals, saving, percentage and the per-contract breakdown (11.53 vs. 9.25 EUR); 404 for an unknown customer, 400 for a missing tariff or reversed period, 422 against a fixed tariff

CI runs one leg per database; unit tests run in both.

Golden-master tests (`tests/EnergyBillingEngine.Tests.Integration/GoldenMaster`): three fixed scenarios are billed by the real service and store on each database, read back with a fresh context and written as canonical JSON (lines, totals and the full calculation tree; no keys or generated numbers; numbers without trailing zeros, because SQL Server returns a `decimal(18,5)` value with all five places (`31.00000`) while the domain builds `31`; both are the same value). Both databases are compared with the same files in `tests/TestData/golden-master`:
- `household-price-change`: March with a price rise on the 16th and five electricity levies, 180.71 EUR
- `night-tariff-interval-dst`: October 15-minute values with a night band, including the 25-hour day, 188.83 EUR
- `mid-month-start-reduced-vat-levy-change`: supply from 10 November billed to 31 January, network fee change on 1 January, 7 % VAT, 207.82 EUR

Every number in the snapshots was recomputed by hand before they were committed. A missing snapshot is written on the first local run (approval test); on CI (`CI=true`) it fails. On a difference, the test names the first changed line and writes `<case>.received.json` next to the snapshot (git-ignored): if the change is intended, copy it over the snapshot and commit both together.

---

## Design Decisions

The main decisions have their own records in `docs/adr/`:
- [ADR 001: SQL Server and Oracle with one model](docs/adr/001-dual-database-provider.md): one context, provider by configuration, one migrations assembly per provider, both tested on every change
- [ADR 002: QuestPDF for invoice PDFs](docs/adr/002-questpdf-choice.md): fluent layout in C#, Community licence, no browser in the container
- [ADR 003: Calculation tree](docs/adr/003-calculation-tree.md): every line stores how its amount was calculated, checked against the bill and never recomputed

[Oracle notes](docs/oracle-notes.md) lists the Oracle EF Core problems we hit (text dates, `NVARCHAR2(2000)`, `''` = `NULL`, quoted identifiers, sequence SQL) and the fixes.

Further decisions in short:

- **Commercial rounding, once per line.** German invoices round half away from zero, and each line is rounded when it is created, so the sum of the printed lines always equals the printed total. Banker's rounding is available explicitly.
- **Refuse, don't round silently.** Prices with more than 6 decimals or quantities with more than 5 are rejected by the domain, because SQL Server would round them on insert and the stored line would no longer match its amount.
- **Calendar days, not instants, for contracts and periods.** Contracts run "from 1 March"; the 23/25-hour clock-change days are one day each for pro-rata prices. Exact hours matter only for interval billing, so each part of a split period also carries its start and end as `DateTimeOffset` in Europe/Berlin. Counting days from those (743 h / 24 = 30.96 days for March) would bill the wrong amount.
- **A period must start with a tariff in effect.** The splitter refuses days without a tariff instead of filling them with the next one, because those days have no agreed price.
- **VAT on the total, once.** VAT is computed on the printed net total per rate, not per line, so the invoice shows one VAT amount that matches its own net total. Rounding per line can differ by a cent per line.
- **Levy rates must cover every day.** A gap or an overlap in the rate table is a configuration error and fails the calculation; billing with a missing rate would undercharge silently.
- **Base price per day = yearly price / 365.** The daily price stays the same all year and can be checked by hand; a leap year costs one extra day. The per-day price is rounded to 6 decimals explicitly.
- **Refuse incomplete interval data.** meter-data-service fills gaps with substitute values, so a missing quarter hour means the data is not ready; billing it would undercharge silently.
- **Invoice numbers from a database sequence.** Unique under concurrent billing runs; a failed run leaves a gap, but a number is never reused. The `NEXT VALUE` SQL differs per provider and lives in one method.
- **Calculation trees as JSON on the line.** A tree of unknown depth does not fit relational columns and is always read with its line, so it is one text column: nvarchar(max) on SQL Server, NCLOB on Oracle. The domain builds it, the JSON format is an infrastructure detail.
- **The explanation is checked against the bill.** A line refuses a quantity or price trace whose result differs from the value it bills. An explanation that does not end in the billed number would be worse than none.
- **Dynamic tariff as two lines with an average price.** Billing thousands of quarter hours as lines would be unreadable, so the invoice shows "kWh × volume-weighted average spot price" and "kWh × markup". The average is rounded to 6 decimals; the difference to the exact sum is at most 0.05 ct per 1,000 kWh, and the line still multiplies out. The per-day spot costs are in the calculation tree.
- **The comparison runs through the billing code.** Both totals are priced by the same method that writes invoices, into drafts that are never saved, instead of by a separate estimate. A second formula would drift from the invoice (levies, rounding, VAT on the net total); this way the fixed total is what the customer's invoice says, and a test bills the period afterwards to prove it. Gross totals, because that is what the customer pays.
- **Deterministic synthetic spot prices.** The variation of an hour depends only on the seed and the hour (SplitMix64, not `Random` or `HashCode`, which differ between runs or .NET versions), so a month is priced the same whether it is billed alone or within a year, and tests can rely on it.
- **Cancel, never edit (Storno).** An issued invoice is final: the customer and the tax office have it. A correction is a credit note with every line reversed, in the same number range, plus a new invoice. A unique index on `CancelledInvoiceId` stops a second credit note even when two cancellations race.
- **The PDF prints, it does not calculate.** Every number on the PDF comes from the saved invoice lines, so the PDF, the API and the calculation tree cannot disagree. It is rendered on request (`GET`), not stored: rendering changes nothing and can be repeated.
- **One migrations assembly per provider.** EF Core migrations contain provider-specific SQL. `UseBillingStore` points each provider at its own assembly, and a model test per provider fails if a change lacks a migration for either database.
- **Explicit date and time types on Oracle.** Oracle's EF Core provider has no native mapping for `DateOnly` and `TimeOnly` and would store them as `NVARCHAR2` text. They are converted to `DATE` and `INTERVAL DAY TO SECOND` instead, and a test pins the column types.
- **EF-generated sequential GUIDs as keys.** SQL Server orders `uniqueidentifier` by its last bytes, so sequential GUIDs keep inserts at the end of the clustered index; time-ordered UUIDv7 values would not.

---

## Roadmap / Next Steps

- Writing customers, contracts and tariffs over the API. They can be read already; today they are created in the database (the integration tests show how)
- Tariff comparison without a chosen tariff: compare against every dynamic tariff on offer and rank them; a golden master for a dynamic invoice
- Quarter-hour spot prices: the European day-ahead auction moved from hourly to 15-minute prices in October 2025; `SpotPrice` would gain a duration
- Later: SEPA direct debit XML, gas billing, MSCONS-driven billing via [edifact-energy-parser](https://github.com/hanan-raza/edifact-energy-parser) and [meter-data-service](https://github.com/hanan-raza/meter-data-service)

---

## Kurzfassung auf Deutsch

Diese Billing-Engine erstellt Stromrechnungen für Endkunden aus zwei Zählerständen oder aus den Viertelstundenwerten des meter-data-service, mit Grundpreis, Arbeitspreis (auch HT/NT), Netzentgelt, Konzessionsabgabe, Stromsteuer, Umlagen und Umsatzsteuer. Ein Abrechnungszeitraum wird bei jeder Preisanpassung tagesgenau zerlegt, auch über die Zeitumstellung mit 23- und 25-Stunden-Tagen hinweg. Geldbeträge sind ein eigener Werttyp mit `decimal`, der kaufmännisch einmal pro Position rundet; Werte mit zu vielen Nachkommastellen werden abgelehnt statt von der Datenbank still gerundet. Jede Rechnungsposition speichert ihren Berechnungsbaum bis hinunter zu Preisen, Zählerständen und Tagen, und GET /api/billing/invoices/{id}/explain erklärt die Rechnung Schritt für Schritt. Rechnungen werden mit QuestPDF als PDF ausgegeben und nie geändert, sondern per Stornorechnung storniert, danach kann der Zeitraum neu abgerechnet werden. Dynamische Tarife (§41a EnWG) werden mit dem stündlichen Day-Ahead-Preis plus Aufschlag abgerechnet, und ein Tarifvergleich rechnet denselben Verbrauch durch denselben Code wie die Rechnung mit Festpreis- und dynamischem Tarif. SQL Server und Oracle sind per Konfiguration wählbar, jeweils mit eigenen EF-Core-Migrationen. Integrationstests und Golden-Master-Tests laufen mit Testcontainers gegen beide Datenbanken und liefern dieselben Rechnungen auf den Cent genau.