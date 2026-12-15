# ADR 003 — Calculation tree for traceable invoices ("Explain my bill")

- Status: Accepted
- Date: 2026-12-15

## Context

The most common billing question from a customer is "where does this amount come from?" An energy invoice is built
from many steps:

- days split at price changes;
- a yearly base price turned into a daily one;
- consumption from two readings, or summed from thousands of 15-minute values;
- consumption shared out by days across tariff and levy changes;
- several levies;
- rounding at each line;
- VAT on the net total.

Call-centre staff and the customer need to follow these steps without reading code. Auditors and the tax office need
an invoice that can be reconstructed years later, after prices and rules have changed.

A log of the calculation would be technical, and it can be lost. Recomputing on request would use today's prices and
rules, not the ones the invoice was made with.

## Decision

1. **Every invoice line stores the tree of its calculation.** A `CalculationNode` has a `Label` (what the value is,
   in words), a `Result`, a `Unit`, a `Formula` (how the value follows from its inputs, in words; none for a plain
   input) and its `Inputs`.
   - The leaves are the facts the calculation started from: prices, meter readings, days, quarter-hour sums.
   - The root of a line is its amount.
   - A node with inputs must have a formula, so a computed value can never pass as a plain input.
2. **The tree is built from the same numbers the line uses, while billing.** It is not reconstructed afterwards.
   `InvoiceLine` refuses a quantity or price tree whose result differs from the value it bills (`EnsureExplains`), so
   the explanation cannot drift from the bill. The VAT line is cross-checked against `VatEngine` in the same way.
3. **Rounding is visible.** Formulas name the rounding ("rounded half away from zero to 6 decimals"). A share by days
   shows both running totals of the cumulative rounding, so a customer or auditor can recompute every cent by hand.
4. **`Invoice.Explain()` joins the line trees under one root**, the gross total = net total + VAT.
   `GET /api/billing/invoices/{id}/explain` returns it as JSON, with the same shape for every node.
5. **Stored as JSON text in one column per line** (`nvarchar(max)` on SQL Server, `NCLOB` on Oracle).
   - A tree of unknown depth does not fit relational columns.
   - It is always read with its line and never queried by its parts.
   - Plain text works on both databases, unlike native JSON types.
   - The JSON format is an infrastructure detail (`CalculationJson`); the domain only knows `CalculationNode`.
6. **Stored, not recomputed.** The tree is the one saved when the invoice was created, so later price or rule changes
   do not alter the explanation of an old invoice. A credit note line explains its quantity as "−1 × quantity of
   line n on invoice R-…", with the original line's tree below it.
7. **Labels name business facts, never technical keys.** Labels use dates, tariff names and invoice numbers, not
   GUIDs. Tests check this.

## Alternatives considered

- **Recompute on request** from the current code and master data. This needs no storage, but it explains an old
  invoice with today's prices and rules and can contradict the printed amount.
- **Separate tables** (node table with parent key). The tree could be queried in SQL, but it would mean recursive
  queries for every read, many rows per invoice, and a schema for something that is only ever read whole.
- **Free-text explanation per line.** Simple, but it can't be checked against the numbers, and it can't be shown as an
  expandable tree in a UI.
- **An expression engine** (formulas as evaluable expressions). The tree would be executable, but that makes it a
  second billing engine to keep in sync. Here the C# code calculates and the tree records what it did.

## Consequences

- Invoices take more storage: every line carries its tree as text. One test stores a tree of about 4,600
  characters, which is why Oracle needs `NCLOB` instead of its default `NVARCHAR2(2000)`.
- Every new calculation step must build its node. The guard in `InvoiceLine` and the test that every line tree ends in
  its amount make a forgotten or wrong node fail fast.
- Invoices created before trees existed have `Calculation = null`; the explain endpoint answers 409 for them.
- Changing a label or formula text changes the golden-master snapshots. The diff is reviewed like any other change to
  what a customer sees.
- The tree is the basis for the "explain my bill" view in the portal, and for a tariff comparison that shows *why*
  one tariff is cheaper.
