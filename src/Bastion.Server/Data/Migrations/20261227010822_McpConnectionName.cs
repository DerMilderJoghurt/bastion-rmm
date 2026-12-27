using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class McpConnectionName : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "program",
                table: "mcp_connections",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            // Bei schon verbundenen Programmen steht es noch in der eigenen Anmeldung, wenn sie eine haben.
            migrationBuilder.Sql("UPDATE mcp_connections c SET program = left(m.name, 200) FROM mcp_clients m WHERE m.client_id = c.client_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "program",
                table: "mcp_connections");
        }
    }
}
