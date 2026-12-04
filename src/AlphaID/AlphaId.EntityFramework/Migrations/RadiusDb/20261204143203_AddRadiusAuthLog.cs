using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaId.EntityFramework.Migrations.RadiusDb
{
    /// <inheritdoc />
    public partial class AddRadiusAuthLog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RadiusAuthLog",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AuthMethod = table.Column<int>(type: "int", nullable: false),
                    ClientId = table.Column<int>(type: "int", nullable: false),
                    ClientName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    SourceIp = table.Column<string>(type: "varchar(45)", unicode: false, maxLength: 45, nullable: false),
                    UserName = table.Column<string>(type: "varchar(256)", unicode: false, maxLength: 256, nullable: true),
                    CallingStationId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true),
                    Succeeded = table.Column<bool>(type: "bit", nullable: false),
                    FailureReason = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    WhenRecorded = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RadiusAuthLog", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RadiusAuthLog_CallingStationId",
                table: "RadiusAuthLog",
                column: "CallingStationId");

            migrationBuilder.CreateIndex(
                name: "IX_RadiusAuthLog_ClientId",
                table: "RadiusAuthLog",
                column: "ClientId");

            migrationBuilder.CreateIndex(
                name: "IX_RadiusAuthLog_Succeeded",
                table: "RadiusAuthLog",
                column: "Succeeded");

            migrationBuilder.CreateIndex(
                name: "IX_RadiusAuthLog_UserName",
                table: "RadiusAuthLog",
                column: "UserName");

            migrationBuilder.CreateIndex(
                name: "IX_RadiusAuthLog_WhenRecorded",
                table: "RadiusAuthLog",
                column: "WhenRecorded");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RadiusAuthLog");
        }
    }
}
