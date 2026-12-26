using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class SignInProtection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ip_blocks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    address = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    auto = table.Column<bool>(type: "boolean", nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    until_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    hits = table.Column<long>(type: "bigint", nullable: false),
                    last_hit_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ip_blocks", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "login_attempts",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    user_name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ip = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    country = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    browser = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    result = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    details = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    seen = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_login_attempts", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ip_blocks_address",
                table: "ip_blocks",
                column: "address",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_login_attempts_at_utc",
                table: "login_attempts",
                column: "at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_login_attempts_seen",
                table: "login_attempts",
                column: "seen",
                filter: "NOT seen");

            migrationBuilder.CreateIndex(
                name: "ix_login_attempts_user_id",
                table: "login_attempts",
                column: "user_id");

            // Was der Activity Feed über Anmeldungen schon weiß. Als bestätigt, sonst stünde nach dem Update eine große Zahl in der Seitenleiste.
            migrationBuilder.Sql("""
                INSERT INTO login_attempts (at_utc, user_id, user_name, ip, browser, result, details, seen)
                SELECT time_utc, user_id, left(user_name, 64), left(ip, 45), '',
                       CASE WHEN action IN ('login', 'login.recovery') THEN 'ok' WHEN action = 'login.locked' THEN 'locked' ELSE 'failed' END,
                       left(CASE WHEN error = '' THEN details WHEN details = '' THEN error ELSE error || ' (' || details || ')' END, 500), true
                FROM audit_log WHERE action IN ('login', 'login.recovery', 'login.failed', 'login.locked', 'login.2fa.failed')
                ORDER BY time_utc, id;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ip_blocks");

            migrationBuilder.DropTable(
                name: "login_attempts");
        }
    }
}
