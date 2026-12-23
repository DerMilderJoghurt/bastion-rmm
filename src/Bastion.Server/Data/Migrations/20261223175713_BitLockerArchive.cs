using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class BitLockerArchive : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "bitlocker_archive",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    hostname = table.Column<string>(type: "text", nullable: false),
                    serial_number = table.Column<string>(type: "text", nullable: true),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    customer_name = table.Column<string>(type: "text", nullable: true),
                    site_name = table.Column<string>(type: "text", nullable: true),
                    drive = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    key_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    label = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    secret = table.Column<string>(type: "text", nullable: false),
                    current = table.Column<bool>(type: "boolean", nullable: false),
                    first_seen_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_seen_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    removed_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bitlocker_archive", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bitlocker_archive_agent_id",
                table: "bitlocker_archive",
                column: "agent_id");

            migrationBuilder.CreateIndex(
                name: "ix_bitlocker_archive_key_id",
                table: "bitlocker_archive",
                column: "key_id");

            // Als Auslöser, damit kein Weg, auf dem ein Gerät verschwindet, die Schlüssel vergisst. Er läuft, bevor die Datenbank sie mit löscht.
            migrationBuilder.Sql("""
                CREATE FUNCTION archive_bitlocker_keys() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    INSERT INTO bitlocker_archive (id, agent_id, hostname, serial_number, customer_id, customer_name, site_name, drive, key_id, label, secret, current,
                                                   first_seen_utc, last_seen_utc, removed_utc)
                    SELECT k.id, OLD.id, OLD.hostname, OLD.serial_number, c.id, c.name, s.name, k.drive, k.key_id, k.label, k.secret, k.current, k.first_seen_utc, k.last_seen_utc, now()
                      FROM bitlocker_keys k LEFT JOIN sites s ON s.id = OLD.site_id LEFT JOIN customers c ON c.id = s.customer_id
                     WHERE k.agent_id = OLD.id AND k.secret IS NOT NULL;
                    RETURN OLD;
                END $$;
                CREATE TRIGGER archive_bitlocker_keys BEFORE DELETE ON agents FOR EACH ROW EXECUTE FUNCTION archive_bitlocker_keys();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER archive_bitlocker_keys ON agents; DROP FUNCTION archive_bitlocker_keys();");

            migrationBuilder.DropTable(
                name: "bitlocker_archive");
        }
    }
}
