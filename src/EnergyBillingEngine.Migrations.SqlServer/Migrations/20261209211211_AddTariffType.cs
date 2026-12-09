using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnergyBillingEngine.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AddTariffType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Every tariff before this migration has a fixed price. (A default of "" would be NULL in Oracle.)
            migrationBuilder.AddColumn<string>(
                name: "Type",
                table: "Tariffs",
                type: "varchar(16)",
                unicode: false,
                maxLength: 16,
                nullable: false,
                defaultValue: "Fixed");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Type",
                table: "Tariffs");
        }
    }
}
