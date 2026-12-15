# ADR 002 — QuestPDF for invoice PDFs

- Status: Accepted
- Date: 2026-12-15

## Context

Customers get their invoice as a PDF: issuer, recipient, supply data (contract, market location, period), a line
table, totals and the VAT breakdown, and a credit note that names the invoice it cancels. An invoice with many lines
must break across pages with the table header repeated.

The requirements for the library:

- It runs in-process on .NET 10, on Linux containers as well as Windows, with no external service or browser.
- The layout is defined in code, so it is reviewed, versioned and tested like the rest of the engine.
- There are no runtime or per-document fees.
- The output can be checked in automated tests.

## Decision

Use **QuestPDF** with the **Community licence**, behind the `IInvoicePdfRenderer` port.

- **Fluent C# layout** (rows, columns, tables, page header and footer) with automatic paging. Table headers repeat on
  each page without extra code.
- **No runtime cost.** The Community licence is free for individuals, open-source projects and companies under a
  revenue limit. A larger company buys a Professional or Enterprise licence. That is a fixed fee, not per document.
  The licence is set once in the renderer (`QuestPDF.Settings.License = LicenseType.Community`). Check the current
  terms on questpdf.com before a commercial deployment.
- **Self-contained.** It ships its own rendering engine as a NuGet package, with no headless Chrome or wkhtmltopdf to
  install and patch in the container.
- **Testable.** The tests read the text of the generated PDF back with PdfPig and assert the printed numbers. The
  renderer's `Compose` method can also render pages to images, to check the layout by eye.

The renderer only prints. Every number on the PDF comes from the saved invoice lines, so the PDF, the API and the
calculation tree cannot disagree. PDFs are rendered on request (`GET /api/billing/invoices/{id}/pdf`), not stored:
rendering changes nothing and can be repeated.

## Alternatives considered

- **HTML to PDF** (Playwright/Puppeteer, wkhtmltopdf). Templates are familiar, but this needs a browser in the
  container (several hundred MB, plus its security updates), is slow to start, and page breaks in long tables are
  fiddly with CSS. wkhtmltopdf is no longer maintained.
- **iText.** Mature and powerful, but AGPL or a commercial licence. AGPL would force the service's source to be open
  to its users, and the commercial licence costs more than QuestPDF's.
- **PdfSharp/MigraDoc.** MIT licensed, but a lower-level API, and the layout model (paragraphs, manual table splitting)
  takes more code for the same invoice.
- **A report server or a document-generation service.** This suits a large deployment with many document types, but
  it is an extra system to run for one document.

## Consequences

- A company above the Community revenue limit must buy a QuestPDF licence. The port keeps a switch to another
  library local to `Infrastructure/Pdf`.
- QuestPDF has frequent releases. Updates are tested by the PDF text tests.
- The layout is code, so a change to the invoice design needs a developer, not a template editor. For an invoice whose
  legal content changes rarely, that is acceptable.
- Fonts are embedded by QuestPDF. Non-ASCII names (ä, ö, ü, ß) are covered by a test.
