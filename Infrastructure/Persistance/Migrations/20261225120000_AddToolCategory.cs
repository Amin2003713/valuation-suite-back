using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Persistence.DbContexts;

#nullable disable

namespace Persistence.Migrations
{
    /// <summary>
    ///     Adds the editable tool category and visibility flag. Existing valuation
    ///     tools are marked "valuation" (staff-only); every other tool stays
    ///     "assessment" and is published to users.
    /// </summary>
    [DbContext(typeof(ValuationDbContext))]
    [Migration("20261225120000_AddToolCategory")]
    public partial class AddToolCategory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Category",
                table: "ToolForms",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: false,
                defaultValue: "assessment");

            migrationBuilder.AddColumn<bool>(
                name: "IsPublished",
                table: "ToolForms",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.Sql(
                """
                UPDATE [ToolForms]
                SET [Category] = 'valuation'
                WHERE [ToolCode] IN (
                    'STARTUP-VAL', 'KNOWHOW-PRO', 'INTANGIBLE', 'BRAND-VAL', 'TRADEMARK-VAL',
                    'PATENT-VAL', 'PHARMA-IP', 'IPSCORE', 'PVI', 'RNPV', 'SOFT-VAL', 'BINOMIAL'
                );
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Category",
                table: "ToolForms");

            migrationBuilder.DropColumn(
                name: "IsPublished",
                table: "ToolForms");
        }
    }
}
