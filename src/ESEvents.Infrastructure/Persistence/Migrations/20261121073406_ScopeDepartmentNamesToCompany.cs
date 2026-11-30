using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ESEvents.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ScopeDepartmentNamesToCompany : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_departments_CompanyId",
                table: "departments");

            migrationBuilder.DropIndex(
                name: "IX_departments_NormalizedName",
                table: "departments");

            migrationBuilder.CreateIndex(
                name: "IX_departments_CompanyId_NormalizedName",
                table: "departments",
                columns: new[] { "CompanyId", "NormalizedName" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_departments_CompanyId_NormalizedName",
                table: "departments");

            migrationBuilder.CreateIndex(
                name: "IX_departments_CompanyId",
                table: "departments",
                column: "CompanyId");

            migrationBuilder.CreateIndex(
                name: "IX_departments_NormalizedName",
                table: "departments",
                column: "NormalizedName",
                unique: true);
        }
    }
}
