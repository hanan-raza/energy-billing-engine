# Oracle notes

Problems we hit while running the billing model on Oracle (23ai Free, `gvenzl/oracle-free:23-slim`) with the
`Oracle.EntityFrameworkCore` provider (10.23.x), and what the code does about each. SQL Server needed none of these
workarounds. Background: [ADR 001](adr/001-dual-database-provider.md).

## Type mappings

### `DateOnly` and `TimeOnly` become text

The Oracle provider has no native mapping for `DateOnly` and `TimeOnly`. It falls back to `NVARCHAR2` columns, so
dates would compare as strings and accept any text. We found this by reading the first generated Oracle migration.

**Fix:** `OracleConversions.Apply` (called from `ConfigureConventions` when `Database.IsOracle()`) converts:
- `DateOnly` to `DATE`, stored as midnight. Oracle `DATE` always has a time part, so midnight stands for the day itself.
- `TimeOnly` to `INTERVAL DAY(0) TO SECOND(0)`. Oracle has no `TIME` type, so a time of day is an interval since
  midnight. Time-of-use bands start on whole minutes, so seconds without fractions are enough.

A model test pins these column types, so a provider update that changes them fails without a database.

### Unbounded text is `NVARCHAR2(2000)`

A string property without a maximum length is `nvarchar(max)` on SQL Server, but `NVARCHAR2(2000)` on Oracle. Calculation
trees are JSON and easily pass 2,000 characters; Oracle refuses a value longer than the column (ORA-12899) instead of
truncating it.

**Fix:** `OracleConversions.ApplyColumnTypes` maps `InvoiceLine.Calculation` to `NCLOB`. An integration test stores
a tree of about 4,600 characters on both databases.

### Decimal precision

`HasPrecision(18, 6)` becomes `DECIMAL(18,6)` in the Oracle migration (Oracle stores it as `NUMBER(18,6)`), the same
precision as on SQL Server. The scales come from one place (`Precision`: prices 6, quantities 5, amounts 2).

Both databases **round silently** to the column's scale when a value has more decimals. Neither raises an error. So the
domain refuses prices and quantities with too many decimals before they reach the database, and the model tests pin
every scale.

The returned value can also differ in form. SQL Server returns a `decimal(18,5)` column with all five places
(`31.00000`, checked with `sqlcmd`), while the domain builds `31`. That's the same value but a different text. The
golden-master snapshots therefore normalise decimals before comparing, so both databases are held to the same values,
not the same storage details.

### GUID keys are `RAW(16)` and not sequential

`Guid` keys map to `RAW(16)`. EF Core's sequential GUID generator is specific to SQL Server, so Oracle keys are random
and inserts scatter across the primary key index. At billing volumes this hasn't mattered. With a large invoice table,
generate time-ordered keys or use a number sequence for the key.

## Empty strings are `NULL`

Oracle treats `''` as `NULL`. Two consequences:

- The domain refuses blank text for required values (`Text.Required`), so an empty string never reaches a `NOT NULL`
  column at runtime.
- **EF Core migrations**: when a required string column is added to an existing table, EF generates
  `defaultValue: ""`. On Oracle that is a `NULL` default for a `NOT NULL` column, which cannot fill the rows already in
  the table. EF generated it twice so far, for `Invoices.Status` / `Type` (Storno) and `Tariffs.Type` (dynamic
  tariffs), and both were corrected by hand before the migrations were applied.
  **Always replace the generated `""` with a real default** (`"Draft"`, `"Invoice"`, `"Fixed"`) in both providers'
  migrations.

## Identifiers and raw SQL

EF Core quotes every identifier on Oracle (`"Invoices"`, `"InvoiceNumbers"`), and quoted identifiers are
case-sensitive. Hand-written SQL must use the same quoting and casing. An unquoted `InvoiceNumbers` would be looked up as
`INVOICENUMBERS` and not found.

### Sequences

Invoice numbers come from the database sequence `InvoiceNumbers`, created by the same EF migration on both databases.
Reading the next value needs different SQL:

| Database   | SQL |
|------------|-----|
| SQL Server | `SELECT NEXT VALUE FOR [InvoiceNumbers] AS [Value]` |
| Oracle     | `SELECT "InvoiceNumbers".NEXTVAL AS "Value" FROM DUAL` |

`SqlQueryRaw<long>` expects the column to be called `Value`, quoted in Oracle's case. The query is run with
`ToListAsync` as written, because SQL Server allows `NEXT VALUE FOR` only at the top level of a query, and EF Core
would otherwise wrap it in a subquery. This is the only provider-specific SQL in the store
(`EfBillingStore.NextInvoiceNumberAsync`).

## SQL dialect

`UseOracle(..., o => o.UseOracleSQLCompatibility(OracleSQLCompatibility.DatabaseVersion23))` pins the generated SQL to
23ai, the version of the compose image and the test container. The generated migrations and queries then don't depend
on which server the EF tools happen to reach. For an older production server (19c), set the matching version and
regenerate the migrations.

## Tooling and containers

- **EF tools:** the design-time context reads the same configuration as the API. Set the provider and connection
  string as environment variables in the same command:

  ```bash
  BillingEngine__Database=Oracle \
  ConnectionStrings__Billing="User Id=billing;Password=Billing_Dev_2026!;Data Source=localhost:1521/FREEPDB1" \
  dotnet dotnet-ef migrations add <Name> --project src/EnergyBillingEngine.Migrations.Oracle --startup-project src/EnergyBillingEngine.Api
  ```

- **Image size:** `gvenzl/oracle-free:23-slim` is about 3 GB; the `-faststart` variant is about 6.5 GB. On a small disk
  use `23-slim`. Docker Desktop's WSL disk does not shrink after removing images, so compact it now and then.
- **Start-up time:** Oracle takes noticeably longer to start than SQL Server. The integration tests start one container
  per database for the whole run (a collection fixture), and the two databases start in parallel.
- **Connection string:** the service name of the pluggable database is `FREEPDB1`, not the container's SID `FREE`.
