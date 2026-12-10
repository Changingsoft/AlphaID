using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaId.EntityFramework.Migrations.RadiusDb
{
    /// <inheritdoc />
    public partial class AddAccountingSessionClass : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SessionClass",
                table: "AccountingSession",
                type: "varchar(64)",
                unicode: false,
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AccountingSession_SessionClass",
                table: "AccountingSession",
                column: "SessionClass");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AccountingSession_SessionClass",
                table: "AccountingSession");

            migrationBuilder.DropColumn(
                name: "SessionClass",
                table: "AccountingSession");
        }
    }
}
