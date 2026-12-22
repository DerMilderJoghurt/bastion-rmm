using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class InstallTokenLimits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "max_enrollments",
                table: "install_tokens",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "token_prefix",
                table: "install_tokens",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "max_enrollments",
                table: "install_tokens");

            migrationBuilder.DropColumn(
                name: "token_prefix",
                table: "install_tokens");
        }
    }
}
