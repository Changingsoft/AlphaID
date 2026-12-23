using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaId.EntityFramework.Migrations.RadiusDb
{
    /// <inheritdoc />
    public partial class AddRadiusQuotaPolicyAndCapabilities : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PortalMode",
                table: "RadiusClient",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ThrottleMode",
                table: "RadiusClient",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "RadiusQuotaPolicy",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SubjectId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    UplinkQuotaBytes = table.Column<long>(type: "bigint", nullable: true),
                    DownlinkQuotaBytes = table.Column<long>(type: "bigint", nullable: true),
                    Action = table.Column<int>(type: "int", nullable: false),
                    ThrottleFilterId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    PortalFilterId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    PortalVlanId = table.Column<int>(type: "int", nullable: true),
                    PortalUrl = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: true),
                    Remark = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    WhenCreated = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    WhenChanged = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RadiusQuotaPolicy", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RadiusQuotaPolicy_SubjectId",
                table: "RadiusQuotaPolicy",
                column: "SubjectId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RadiusQuotaPolicy");

            migrationBuilder.DropColumn(
                name: "PortalMode",
                table: "RadiusClient");

            migrationBuilder.DropColumn(
                name: "ThrottleMode",
                table: "RadiusClient");
        }
    }
}
