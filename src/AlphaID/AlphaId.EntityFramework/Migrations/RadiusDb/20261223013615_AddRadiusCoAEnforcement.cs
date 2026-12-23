using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaId.EntityFramework.Migrations.RadiusDb
{
    /// <inheritdoc />
    public partial class AddRadiusCoAEnforcement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CoAPort",
                table: "RadiusClient",
                type: "int",
                nullable: false,
                defaultValue: 3799);

            migrationBuilder.AddColumn<string>(
                name: "CoASharedSecret",
                table: "RadiusClient",
                type: "varchar(256)",
                unicode: false,
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "SupportsCoA",
                table: "RadiusClient",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "RadiusEnforcementLog",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SubjectId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    PeriodKey = table.Column<string>(type: "varchar(6)", unicode: false, maxLength: 6, nullable: true),
                    RadiusSessionId = table.Column<long>(type: "bigint", nullable: false),
                    AcctSessionId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true),
                    ClientId = table.Column<int>(type: "int", nullable: false),
                    NasIpAddress = table.Column<string>(type: "varchar(45)", unicode: false, maxLength: 45, nullable: true),
                    UserName = table.Column<string>(type: "varchar(256)", unicode: false, maxLength: 256, nullable: true),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Succeeded = table.Column<bool>(type: "bit", nullable: false),
                    ResponseCode = table.Column<int>(type: "int", nullable: true),
                    ErrorCause = table.Column<int>(type: "int", nullable: true),
                    FailureReason = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    WhenRecorded = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RadiusEnforcementLog", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RadiusQuotaState",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SubjectId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    PeriodKey = table.Column<string>(type: "varchar(6)", unicode: false, maxLength: 6, nullable: false),
                    EnforcementClaimed = table.Column<bool>(type: "bit", nullable: false),
                    ClaimedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastEnforcedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    EnforcementAttempts = table.Column<int>(type: "int", nullable: false),
                    NextRetryAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastError = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    WhenCreated = table.Column<DateTime>(type: "datetime2", nullable: false),
                    WhenUpdated = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RadiusQuotaState", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RadiusEnforcementLog_ClientId",
                table: "RadiusEnforcementLog",
                column: "ClientId");

            migrationBuilder.CreateIndex(
                name: "IX_RadiusEnforcementLog_RadiusSessionId",
                table: "RadiusEnforcementLog",
                column: "RadiusSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_RadiusEnforcementLog_SubjectId_PeriodKey",
                table: "RadiusEnforcementLog",
                columns: new[] { "SubjectId", "PeriodKey" });

            migrationBuilder.CreateIndex(
                name: "IX_RadiusEnforcementLog_WhenRecorded",
                table: "RadiusEnforcementLog",
                column: "WhenRecorded");

            migrationBuilder.CreateIndex(
                name: "IX_RadiusQuotaState_SubjectId_PeriodKey",
                table: "RadiusQuotaState",
                columns: new[] { "SubjectId", "PeriodKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RadiusEnforcementLog");

            migrationBuilder.DropTable(
                name: "RadiusQuotaState");

            migrationBuilder.DropColumn(
                name: "CoAPort",
                table: "RadiusClient");

            migrationBuilder.DropColumn(
                name: "CoASharedSecret",
                table: "RadiusClient");

            migrationBuilder.DropColumn(
                name: "SupportsCoA",
                table: "RadiusClient");
        }
    }
}
