using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class AdminPasswords : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "admin_accounts",
                columns: table => new
                {
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    message = table.Column<string>(type: "text", nullable: true),
                    requested_by = table.Column<string>(type: "text", nullable: true),
                    viewed_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    viewed_by = table.Column<string>(type: "text", nullable: true),
                    checked_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    attempt_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_admin_accounts", x => x.agent_id);
                    table.ForeignKey(
                        name: "fk_admin_accounts_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "admin_passwords",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    secret = table.Column<string>(type: "text", nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    from_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    to_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    end_reason = table.Column<string>(type: "text", nullable: true),
                    removed_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    hostname = table.Column<string>(type: "text", nullable: true),
                    serial_number = table.Column<string>(type: "text", nullable: true),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    customer_name = table.Column<string>(type: "text", nullable: true),
                    site_name = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_admin_passwords", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "scope_rules",
                columns: table => new
                {
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    scope = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    target = table.Column<Guid>(type: "uuid", nullable: false),
                    json = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_scope_rules", x => new { x.kind, x.scope, x.target });
                });

            migrationBuilder.CreateIndex(
                name: "ix_admin_passwords_agent_id",
                table: "admin_passwords",
                column: "agent_id");

            migrationBuilder.CreateIndex(
                name: "ix_admin_passwords_agent_id_state",
                table: "admin_passwords",
                columns: new[] { "agent_id", "state" },
                unique: true,
                filter: "state <> 'old' AND removed_utc IS NULL");

            // Als Auslöser, damit kein Weg, auf dem ein Gerät verschwindet, die Zuordnung verliert. Er läuft, bevor die Datenbank das Gerät löscht.
            migrationBuilder.Sql("""
                CREATE FUNCTION keep_admin_passwords() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    UPDATE admin_passwords p SET removed_utc = now(), hostname = OLD.hostname, serial_number = OLD.serial_number,
                           customer_id = x.customer_id, customer_name = x.customer_name, site_name = x.site_name
                      FROM (SELECT 1) one LEFT JOIN (SELECT s.name AS site_name, c.id AS customer_id, c.name AS customer_name
                              FROM sites s JOIN customers c ON c.id = s.customer_id WHERE s.id = OLD.site_id) x ON true
                     WHERE p.agent_id = OLD.id AND p.removed_utc IS NULL;
                    RETURN OLD;
                END $$;
                CREATE TRIGGER keep_admin_passwords BEFORE DELETE ON agents FOR EACH ROW EXECUTE FUNCTION keep_admin_passwords();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER keep_admin_passwords ON agents; DROP FUNCTION keep_admin_passwords();");
            migrationBuilder.DropTable(
                name: "admin_accounts");

            migrationBuilder.DropTable(
                name: "admin_passwords");

            migrationBuilder.DropTable(
                name: "scope_rules");
        }
    }
}
