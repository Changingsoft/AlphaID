using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaId.EntityFramework.Migrations.RadiusDb
{
    /// <inheritdoc />
    public partial class ReplaceAuthFieldsWithFlags : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 先加新列（默认 0），在删除旧列之前完成数据回填。
            migrationBuilder.AddColumn<int>(
                name: "AllowedAuthenticationMethods",
                table: "RadiusClient",
                type: "int",
                nullable: false,
                defaultValue: 0);

            // 回填历史数据：
            //   - AllowPasswordAuthentication=1 → Pap(1)|MsChapV2(2)|Peap(4) = 7
            //   - AllowMacAuthentication=1       → 追加 Mab(8)
            // 位值与 RadiusAuthenticationMethodFlags 定义一致。
            migrationBuilder.Sql(
                """
                UPDATE RadiusClient
                SET AllowedAuthenticationMethods = AllowedAuthenticationMethods | 7
                WHERE AllowPasswordAuthentication = 1;

                UPDATE RadiusClient
                SET AllowedAuthenticationMethods = AllowedAuthenticationMethods | 8
                WHERE AllowMacAuthentication = 1;
                """);

            // 再删除旧列。
            migrationBuilder.DropColumn(
                name: "AllowMacAuthentication",
                table: "RadiusClient");

            migrationBuilder.DropColumn(
                name: "AllowPasswordAuthentication",
                table: "RadiusClient");

            migrationBuilder.DropColumn(
                name: "AllowedProtocols",
                table: "RadiusClient");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AllowedAuthenticationMethods",
                table: "RadiusClient");

            migrationBuilder.AddColumn<bool>(
                name: "AllowMacAuthentication",
                table: "RadiusClient",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "AllowPasswordAuthentication",
                table: "RadiusClient",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "AllowedProtocols",
                table: "RadiusClient",
                type: "varchar(200)",
                unicode: false,
                maxLength: 200,
                nullable: true);
        }
    }
}
