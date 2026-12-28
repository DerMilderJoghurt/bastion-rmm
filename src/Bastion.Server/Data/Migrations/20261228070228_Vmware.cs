using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class Vmware : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "vmware",
                table: "network_devices",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "vmware_certificate",
                table: "network_devices",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "vmware_port",
                table: "network_devices",
                type: "integer",
                nullable: false,
                defaultValue: 443);

            migrationBuilder.AddColumn<string>(
                name: "vmware_user",
                table: "network_devices",
                type: "character varying(128)",
                maxLength: 128,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "vmwares",
                columns: table => new
                {
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    data_json = table.Column<string>(type: "text", nullable: true),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    v_center = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vmwares", x => x.device_id);
                    table.ForeignKey(
                        name: "fk_vmwares_network_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "network_devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "vmwares");

            migrationBuilder.DropColumn(
                name: "vmware",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "vmware_certificate",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "vmware_port",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "vmware_user",
                table: "network_devices");
        }
    }
}
