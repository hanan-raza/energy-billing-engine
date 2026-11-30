using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnergyBillingEngine.Migrations.Oracle.Migrations
{
    /// <inheritdoc />
    public partial class AddInvoiceLineCalculation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CalculationJson",
                table: "InvoiceLines",
                type: "NCLOB",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CalculationJson",
                table: "InvoiceLines");
        }
    }
}
