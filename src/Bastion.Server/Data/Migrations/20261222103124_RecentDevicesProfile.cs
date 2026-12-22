using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class RecentDevicesProfile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "recent_devices_json",
                table: "users",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "recent_devices_json",
                table: "users");
        }
    }
}
