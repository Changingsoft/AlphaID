using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaId.EntityFramework.Migrations.RadiusDb
{
    /// <inheritdoc />
    public partial class AddAccountingSession : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AccountingSession",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    StatusType = table.Column<int>(type: "int", nullable: false),
                    AcctSessionId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true),
                    UserName = table.Column<string>(type: "varchar(256)", unicode: false, maxLength: 256, nullable: true),
                    SessionTime = table.Column<long>(type: "bigint", nullable: true),
                    InputOctets = table.Column<long>(type: "bigint", nullable: true),
                    OutputOctets = table.Column<long>(type: "bigint", nullable: true),
                    InputPackets = table.Column<long>(type: "bigint", nullable: true),
                    OutputPackets = table.Column<long>(type: "bigint", nullable: true),
                    TerminateCause = table.Column<int>(type: "int", nullable: true),
                    DelayTime = table.Column<long>(type: "bigint", nullable: true),
                    CallingStationId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true),
                    CalledStationId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true),
                    NasIdentifier = table.Column<string>(type: "varchar(256)", unicode: false, maxLength: 256, nullable: true),
                    FramedIpAddress = table.Column<string>(type: "varchar(45)", unicode: false, maxLength: 45, nullable: true),
                    NasIpAddress = table.Column<string>(type: "varchar(45)", unicode: false, maxLength: 45, nullable: true),
                    NasSourceIpAddress = table.Column<string>(type: "varchar(45)", unicode: false, maxLength: 45, nullable: true),
                    WhenRecorded = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountingSession", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AccountingSession_AcctSessionId",
                table: "AccountingSession",
                column: "AcctSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_AccountingSession_CallingStationId",
                table: "AccountingSession",
                column: "CallingStationId");

            migrationBuilder.CreateIndex(
                name: "IX_AccountingSession_StatusType",
                table: "AccountingSession",
                column: "StatusType");

            migrationBuilder.CreateIndex(
                name: "IX_AccountingSession_UserName",
                table: "AccountingSession",
                column: "UserName");

            migrationBuilder.CreateIndex(
                name: "IX_AccountingSession_WhenRecorded",
                table: "AccountingSession",
                column: "WhenRecorded");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AccountingSession");
        }
    }
}
