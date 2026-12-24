using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class Tags : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tags",
                columns: table => new
                {
                    key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    color = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tags", x => x.key);
                });

            // Alles, was schon irgendwo steht. Bei verschiedener Schreibweise gewinnt die häufigste.
            migrationBuilder.Sql("""
                INSERT INTO tags (key, name, created_utc)
                SELECT DISTINCT ON (lower(t)) lower(t), t, now() FROM (
                    SELECT trim(t) AS t, count(*) AS n FROM (
                        SELECT unnest(tags) AS t FROM agents UNION ALL SELECT unnest(tags) FROM network_devices
                        UNION ALL SELECT unnest(tags || inherited_tags) FROM customers UNION ALL SELECT unnest(tags || inherited_tags) FROM sites
                        UNION ALL SELECT unnest(tags || inherited_tags) FROM assignment_rules) AS x GROUP BY trim(t)) AS y
                WHERE length(t) BETWEEN 1 AND 200 ORDER BY lower(t), n DESC, t
                ON CONFLICT (key) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "tags");
        }
    }
}
