using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class Vulnerabilities : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "vuln_cves",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false),
                    score = table.Column<float>(type: "real", nullable: true),
                    severity = table.Column<short>(type: "smallint", nullable: false),
                    vector = table.Column<string>(type: "text", nullable: true),
                    description = table.Column<string>(type: "text", nullable: true),
                    published_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    modified_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    rank = table.Column<short>(type: "smallint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vuln_cves", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "vuln_exploited",
                columns: table => new
                {
                    cve = table.Column<long>(type: "bigint", nullable: false),
                    added = table.Column<DateOnly>(type: "date", nullable: false),
                    due = table.Column<DateOnly>(type: "date", nullable: true),
                    ransomware = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vuln_exploited", x => x.cve);
                });

            migrationBuilder.CreateTable(
                name: "vuln_feeds",
                columns: table => new
                {
                    id = table.Column<short>(type: "smallint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    state = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    fetched_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tried_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vuln_feeds", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "vuln_fixes",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    args_json = table.Column<string>(type: "jsonb", nullable: false),
                    requested_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vuln_fixes", x => x.id);
                    table.ForeignKey(
                        name: "fk_vuln_fixes_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "vuln_hidden",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    site_id = table.Column<Guid>(type: "uuid", nullable: true),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cve = table.Column<long>(type: "bigint", nullable: false),
                    group_name = table.Column<string>(type: "text", nullable: false),
                    false_positive = table.Column<bool>(type: "boolean", nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    created_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vuln_hidden", x => x.id);
                    table.ForeignKey(
                        name: "fk_vuln_hidden_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_vuln_hidden_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_vuln_hidden_sites_site_id",
                        column: x => x.site_id,
                        principalTable: "sites",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "vuln_history",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cve = table.Column<long>(type: "bigint", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    group_name = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<string>(type: "text", nullable: false),
                    new_version = table.Column<string>(type: "text", nullable: true),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    first_seen_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    gone_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vuln_history", x => x.id);
                    table.ForeignKey(
                        name: "fk_vuln_history_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "vuln_programs",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "text", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    group_name = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<string>(type: "text", nullable: false),
                    publisher = table.Column<string>(type: "text", nullable: true),
                    kind = table.Column<string>(type: "text", nullable: false),
                    path = table.Column<string>(type: "text", nullable: true),
                    packages = table.Column<string>(type: "text", nullable: true),
                    match = table.Column<string>(type: "text", nullable: false),
                    certain = table.Column<bool>(type: "boolean", nullable: false),
                    check_state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    check_steps = table.Column<string>(type: "text", nullable: true),
                    checked_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vuln_programs", x => x.id);
                    table.ForeignKey(
                        name: "fk_vuln_programs_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "vuln_ranges",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    feed = table.Column<short>(type: "smallint", nullable: false),
                    cve = table.Column<long>(type: "bigint", nullable: false),
                    vendor = table.Column<string>(type: "text", nullable: false),
                    product = table.Column<string>(type: "text", nullable: false),
                    version_from = table.Column<string>(type: "text", nullable: true),
                    from_exclusive = table.Column<bool>(type: "boolean", nullable: false),
                    version_to = table.Column<string>(type: "text", nullable: true),
                    to_inclusive = table.Column<bool>(type: "boolean", nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    platforms = table.Column<short>(type: "smallint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vuln_ranges", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "vuln_scans",
                columns: table => new
                {
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    scanned_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    checked_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    requested_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    requested_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    files_json = table.Column<string>(type: "jsonb", nullable: true),
                    unsupported = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vuln_scans", x => x.agent_id);
                    table.ForeignKey(
                        name: "fk_vuln_scans_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "vuln_findings",
                columns: table => new
                {
                    program_id = table.Column<long>(type: "bigint", nullable: false),
                    cve = table.Column<long>(type: "bigint", nullable: false),
                    feed = table.Column<short>(type: "smallint", nullable: false),
                    fixed_version = table.Column<string>(type: "text", nullable: true),
                    last_version = table.Column<string>(type: "text", nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    first_seen_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vuln_findings", x => new { x.program_id, x.cve });
                    table.ForeignKey(
                        name: "fk_vuln_findings_vuln_programs_program_id",
                        column: x => x.program_id,
                        principalTable: "vuln_programs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_vuln_feeds_key",
                table: "vuln_feeds",
                column: "key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_vuln_fixes_agent_id",
                table: "vuln_fixes",
                column: "agent_id");

            migrationBuilder.CreateIndex(
                name: "ix_vuln_hidden_agent_id",
                table: "vuln_hidden",
                column: "agent_id");

            migrationBuilder.CreateIndex(
                name: "ix_vuln_hidden_customer_id",
                table: "vuln_hidden",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_vuln_hidden_cve_group_name",
                table: "vuln_hidden",
                columns: new[] { "cve", "group_name" });

            migrationBuilder.CreateIndex(
                name: "ix_vuln_hidden_site_id",
                table: "vuln_hidden",
                column: "site_id");

            migrationBuilder.CreateIndex(
                name: "ix_vuln_history_agent_id_gone_utc",
                table: "vuln_history",
                columns: new[] { "agent_id", "gone_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_vuln_history_gone_utc",
                table: "vuln_history",
                column: "gone_utc");

            migrationBuilder.CreateIndex(
                name: "ix_vuln_programs_agent_id",
                table: "vuln_programs",
                column: "agent_id");

            migrationBuilder.CreateIndex(
                name: "ix_vuln_ranges_cve_feed",
                table: "vuln_ranges",
                columns: new[] { "cve", "feed" });

            migrationBuilder.CreateIndex(
                name: "ix_vuln_ranges_product_feed",
                table: "vuln_ranges",
                columns: new[] { "product", "feed" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "vuln_cves");

            migrationBuilder.DropTable(
                name: "vuln_exploited");

            migrationBuilder.DropTable(
                name: "vuln_feeds");

            migrationBuilder.DropTable(
                name: "vuln_findings");

            migrationBuilder.DropTable(
                name: "vuln_fixes");

            migrationBuilder.DropTable(
                name: "vuln_hidden");

            migrationBuilder.DropTable(
                name: "vuln_history");

            migrationBuilder.DropTable(
                name: "vuln_ranges");

            migrationBuilder.DropTable(
                name: "vuln_scans");

            migrationBuilder.DropTable(
                name: "vuln_programs");
        }
    }
}
