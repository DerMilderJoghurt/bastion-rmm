using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class CockpitBitLocker : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "cockpit_hidden_json",
                table: "users",
                newName: "cockpit_json");

            migrationBuilder.CreateTable(
                name: "bitlocker_keys",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    drive = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    key_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    label = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    @protected = table.Column<bool>(name: "protected", type: "boolean", nullable: true),
                    method = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    secret = table.Column<string>(type: "text", nullable: true),
                    current = table.Column<bool>(type: "boolean", nullable: false),
                    first_seen_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_seen_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bitlocker_keys", x => x.id);
                    table.ForeignKey(
                        name: "fk_bitlocker_keys_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "update_events",
                columns: table => new
                {
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    update_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    ok = table.Column<bool>(type: "boolean", nullable: false),
                    new_package = table.Column<bool>(type: "boolean", nullable: false),
                    severity = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    released_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_update_events", x => new { x.agent_id, x.source, x.update_id, x.at_utc });
                    table.ForeignKey(
                        name: "fk_update_events_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bitlocker_keys_agent_id_drive_key_id",
                table: "bitlocker_keys",
                columns: new[] { "agent_id", "drive", "key_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_update_events_at_utc",
                table: "update_events",
                column: "at_utc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bitlocker_keys");

            migrationBuilder.DropTable(
                name: "update_events");

            migrationBuilder.RenameColumn(
                name: "cockpit_json",
                table: "users",
                newName: "cockpit_hidden_json");
        }
    }
}
