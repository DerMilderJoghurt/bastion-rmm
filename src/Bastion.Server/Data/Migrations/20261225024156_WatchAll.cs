using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class WatchAll : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "offline_monitoring",
                table: "network_devices",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AlterColumn<bool>(
                name: "offline_monitoring",
                table: "agents",
                type: "boolean",
                nullable: true,
                oldClrType: typeof(bool),
                oldType: "boolean");

            // Bis 0.76.0 stand bei jedem Gerät „an“, gezählt hat es nur bei Servern. Leer heißt jetzt Vorgabe: Server an, Clients aus.
            // Ausschalten ließ es sich nur bei Servern, das bleibt.
            migrationBuilder.Sql("UPDATE agents SET offline_monitoring = NULL WHERE offline_monitoring;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE agents SET offline_monitoring = TRUE WHERE offline_monitoring IS NULL;");
            migrationBuilder.DropColumn(
                name: "offline_monitoring",
                table: "network_devices");

            migrationBuilder.AlterColumn<bool>(
                name: "offline_monitoring",
                table: "agents",
                type: "boolean",
                nullable: false,
                defaultValue: false,
                oldClrType: typeof(bool),
                oldType: "boolean",
                oldNullable: true);
        }
    }
}
