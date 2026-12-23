using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaId.EntityFramework.Migrations.RadiusDb
{
    /// <inheritdoc />
    public partial class AddRadiusSessionAndAuthSession : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SubjectId",
                table: "RadiusDevice",
                type: "varchar(64)",
                unicode: false,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ClientId",
                table: "AccountingSession",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "RadiusSessionId",
                table: "AccountingSession",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RadiusAuthSession",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AuthClass = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    ClientId = table.Column<int>(type: "int", nullable: false),
                    AuthMethod = table.Column<int>(type: "int", nullable: false),
                    UserName = table.Column<string>(type: "varchar(256)", unicode: false, maxLength: 256, nullable: true),
                    CallingStationId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true),
                    SubjectId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    WhenAuthenticated = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RadiusAuthSession", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RadiusSession",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ClientId = table.Column<int>(type: "int", nullable: false),
                    AcctSessionId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false),
                    SessionClass = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    SubjectId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    UserName = table.Column<string>(type: "varchar(256)", unicode: false, maxLength: 256, nullable: true),
                    CallingStationId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true),
                    CalledStationId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true),
                    NasIdentifier = table.Column<string>(type: "varchar(256)", unicode: false, maxLength: 256, nullable: true),
                    FramedIpAddress = table.Column<string>(type: "varchar(45)", unicode: false, maxLength: 45, nullable: true),
                    NasIpAddress = table.Column<string>(type: "varchar(45)", unicode: false, maxLength: 45, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ClosedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    PeriodKey = table.Column<string>(type: "varchar(6)", unicode: false, maxLength: 6, nullable: false),
                    InputOctets = table.Column<long>(type: "bigint", nullable: false),
                    OutputOctets = table.Column<long>(type: "bigint", nullable: false),
                    InputPackets = table.Column<long>(type: "bigint", nullable: false),
                    OutputPackets = table.Column<long>(type: "bigint", nullable: false),
                    SessionTime = table.Column<long>(type: "bigint", nullable: false),
                    TerminateCause = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RadiusSession", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RadiusDevice_SubjectId",
                table: "RadiusDevice",
                column: "SubjectId");

            migrationBuilder.CreateIndex(
                name: "IX_AccountingSession_ClientId",
                table: "AccountingSession",
                column: "ClientId");

            migrationBuilder.CreateIndex(
                name: "IX_AccountingSession_RadiusSessionId",
                table: "AccountingSession",
                column: "RadiusSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_RadiusAuthSession_AuthClass",
                table: "RadiusAuthSession",
                column: "AuthClass",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RadiusAuthSession_SubjectId",
                table: "RadiusAuthSession",
                column: "SubjectId");

            migrationBuilder.CreateIndex(
                name: "IX_RadiusAuthSession_WhenAuthenticated",
                table: "RadiusAuthSession",
                column: "WhenAuthenticated");

            migrationBuilder.CreateIndex(
                name: "IX_RadiusSession_ActiveSession",
                table: "RadiusSession",
                columns: new[] { "ClientId", "AcctSessionId" },
                unique: true,
                filter: "[Status] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_RadiusSession_CallingStationId",
                table: "RadiusSession",
                column: "CallingStationId");

            migrationBuilder.CreateIndex(
                name: "IX_RadiusSession_Status_LastSeenAt",
                table: "RadiusSession",
                columns: new[] { "Status", "LastSeenAt" });

            migrationBuilder.CreateIndex(
                name: "IX_RadiusSession_SubjectId_PeriodKey",
                table: "RadiusSession",
                columns: new[] { "SubjectId", "PeriodKey" });

            migrationBuilder.CreateIndex(
                name: "IX_RadiusSession_UserName",
                table: "RadiusSession",
                column: "UserName");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RadiusAuthSession");

            migrationBuilder.DropTable(
                name: "RadiusSession");

            migrationBuilder.DropIndex(
                name: "IX_RadiusDevice_SubjectId",
                table: "RadiusDevice");

            migrationBuilder.DropIndex(
                name: "IX_AccountingSession_ClientId",
                table: "AccountingSession");

            migrationBuilder.DropIndex(
                name: "IX_AccountingSession_RadiusSessionId",
                table: "AccountingSession");

            migrationBuilder.DropColumn(
                name: "SubjectId",
                table: "RadiusDevice");

            migrationBuilder.DropColumn(
                name: "ClientId",
                table: "AccountingSession");

            migrationBuilder.DropColumn(
                name: "RadiusSessionId",
                table: "AccountingSession");
        }
    }
}
