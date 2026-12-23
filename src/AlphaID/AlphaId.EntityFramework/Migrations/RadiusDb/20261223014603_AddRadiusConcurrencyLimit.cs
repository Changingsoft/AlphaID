using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaId.EntityFramework.Migrations.RadiusDb
{
    /// <inheritdoc />
    public partial class AddRadiusConcurrencyLimit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MaxConcurrentTerminals",
                table: "RadiusQuotaPolicy",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReservationExpiresAt",
                table: "RadiusAuthSession",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_RadiusAuthSession_SubjectId_ReservationExpiresAt",
                table: "RadiusAuthSession",
                columns: new[] { "SubjectId", "ReservationExpiresAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_RadiusAuthSession_SubjectId_ReservationExpiresAt",
                table: "RadiusAuthSession");

            migrationBuilder.DropColumn(
                name: "MaxConcurrentTerminals",
                table: "RadiusQuotaPolicy");

            migrationBuilder.DropColumn(
                name: "ReservationExpiresAt",
                table: "RadiusAuthSession");
        }
    }
}
