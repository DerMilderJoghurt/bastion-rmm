using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class OwnPackageCleanup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "keep_days",
                table: "own_packages",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "keep_versions",
                table: "own_packages",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "keep_days",
                table: "own_packages");

            migrationBuilder.DropColumn(
                name: "keep_versions",
                table: "own_packages");
        }
    }
}
