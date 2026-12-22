using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class RustDeskOnRequest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "removing",
                table: "rustdesk_devices",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "wanted",
                table: "rustdesk_devices",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Bis 0.63.0 kam RustDesk von selbst auf die Geräte. Was Bastion schon installiert hat, bleibt.
            migrationBuilder.Sql("UPDATE rustdesk_devices SET wanted = true WHERE own");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "removing",
                table: "rustdesk_devices");

            migrationBuilder.DropColumn(
                name: "wanted",
                table: "rustdesk_devices");
        }
    }
}
