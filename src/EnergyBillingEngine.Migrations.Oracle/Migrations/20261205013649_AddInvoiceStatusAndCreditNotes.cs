using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnergyBillingEngine.Migrations.Oracle.Migrations
{
    /// <inheritdoc />
    public partial class AddInvoiceStatusAndCreditNotes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CancelledInvoiceId",
                table: "Invoices",
                type: "RAW(16)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "IssuedOn",
                table: "Invoices",
                type: "DATE",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "Invoices",
                type: "VARCHAR2(16)",
                unicode: false,
                maxLength: 16,
                nullable: false,
                defaultValue: "Draft");

            migrationBuilder.AddColumn<string>(
                name: "Type",
                table: "Invoices",
                type: "VARCHAR2(16)",
                unicode: false,
                maxLength: 16,
                nullable: false,
                defaultValue: "Invoice");

            // Invoices with a VAT line were final when they were created; older ones (no VAT line) stay drafts.
            // Their issue date was never recorded, so IssuedOn stays empty. (A default of "" would be NULL in Oracle.)
            migrationBuilder.Sql(
                "UPDATE \"Invoices\" SET \"Status\" = 'Issued' " +
                "WHERE EXISTS (SELECT 1 FROM \"InvoiceLines\" WHERE \"InvoiceLines\".\"InvoiceId\" = \"Invoices\".\"Id\" AND \"InvoiceLines\".\"Type\" = 'Vat')");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_CancelledInvoiceId",
                table: "Invoices",
                column: "CancelledInvoiceId",
                unique: true,
                filter: "\"CancelledInvoiceId\" IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_Invoices_Invoices_CancelledInvoiceId",
                table: "Invoices",
                column: "CancelledInvoiceId",
                principalTable: "Invoices",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Invoices_Invoices_CancelledInvoiceId",
                table: "Invoices");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_CancelledInvoiceId",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "CancelledInvoiceId",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "IssuedOn",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "Type",
                table: "Invoices");
        }
    }
}
