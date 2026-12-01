using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaId.EntityFramework.Migrations.RadiusDb
{
    /// <inheritdoc />
    public partial class AddRadiusClientAndDevice : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RadiusClient",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    IpAddress = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    SharedSecret = table.Column<string>(type: "varchar(256)", unicode: false, maxLength: 256, nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    AllowPasswordAuthentication = table.Column<bool>(type: "bit", nullable: false),
                    AllowMacAuthentication = table.Column<bool>(type: "bit", nullable: false),
                    AllowedProtocols = table.Column<string>(type: "varchar(200)", unicode: false, maxLength: 200, nullable: true),
                    Remark = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    WhenCreated = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    WhenChanged = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RadiusClient", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RadiusDevice",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    MacAddress = table.Column<string>(type: "varchar(12)", unicode: false, maxLength: 12, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    Owner = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Remark = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    WhenCreated = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    WhenChanged = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RadiusDevice", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RadiusClient_IpAddress",
                table: "RadiusClient",
                column: "IpAddress");

            migrationBuilder.CreateIndex(
                name: "IX_RadiusClient_Name",
                table: "RadiusClient",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_RadiusDevice_MacAddress",
                table: "RadiusDevice",
                column: "MacAddress",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RadiusClient");

            migrationBuilder.DropTable(
                name: "RadiusDevice");
        }
    }
}
