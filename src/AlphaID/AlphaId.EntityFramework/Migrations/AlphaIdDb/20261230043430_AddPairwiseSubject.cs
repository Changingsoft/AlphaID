using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaId.EntityFramework.Migrations.AlphaIdDb
{
    /// <inheritdoc />
    public partial class AddPairwiseSubject : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OidcPairwiseSubject",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ClientId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    SubjectId = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    PairwiseSubjectId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Algorithm = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastIssuedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ResetAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OidcPairwiseSubject", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OidcPairwiseSubject_ClientId_PairwiseSubjectId",
                table: "OidcPairwiseSubject",
                columns: new[] { "ClientId", "PairwiseSubjectId" },
                unique: true,
                filter: "[ResetAt] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OidcPairwiseSubject_ClientId_SubjectId",
                table: "OidcPairwiseSubject",
                columns: new[] { "ClientId", "SubjectId" },
                unique: true,
                filter: "[ResetAt] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OidcPairwiseSubject_SubjectId",
                table: "OidcPairwiseSubject",
                column: "SubjectId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OidcPairwiseSubject");
        }
    }
}
