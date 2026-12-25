using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class SnmpWalkDefault : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "snmp_walk_max",
                table: "network_devices",
                type: "integer",
                nullable: false,
                defaultValue: 100000,
                oldClrType: typeof(int),
                oldType: "integer",
                oldDefaultValue: 5000);
            // Einmalig auch für vorhandene Geräte, seit 0.76.1 liest Bastion die Werte von selbst.
            migrationBuilder.Sql("update network_devices set snmp_walk_max = 100000 where snmp_walk_max < 100000");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "snmp_walk_max",
                table: "network_devices",
                type: "integer",
                nullable: false,
                defaultValue: 5000,
                oldClrType: typeof(int),
                oldType: "integer",
                oldDefaultValue: 100000);
        }
    }
}
