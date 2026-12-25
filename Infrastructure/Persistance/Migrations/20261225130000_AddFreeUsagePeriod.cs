using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Persistence.DbContexts;

#nullable disable

namespace Persistence.Migrations
{
    /// <summary>
    ///     Adds the admin-defined free-usage period to the payment settings row:
    ///     mode (none / all-free / new-users-pro) and the UTC window.
    /// </summary>
    [DbContext(typeof(ValuationDbContext))]
    [Migration("20261225130000_AddFreeUsagePeriod")]
    public partial class AddFreeUsagePeriod : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PromoMode",
                table: "PaymentSettings",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "none");

            migrationBuilder.AddColumn<DateTime>(
                name: "PromoStartsAt",
                table: "PaymentSettings",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PromoEndsAt",
                table: "PaymentSettings",
                type: "datetime2",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PromoMode",
                table: "PaymentSettings");

            migrationBuilder.DropColumn(
                name: "PromoStartsAt",
                table: "PaymentSettings");

            migrationBuilder.DropColumn(
                name: "PromoEndsAt",
                table: "PaymentSettings");
        }
    }
}
