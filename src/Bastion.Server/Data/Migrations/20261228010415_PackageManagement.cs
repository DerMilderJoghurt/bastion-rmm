using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class PackageManagement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "every",
                table: "patch_policies",
                type: "integer",
                nullable: false,
                defaultValue: 240);

            migrationBuilder.AddColumn<bool>(
                name: "from_boot",
                table: "patch_policies",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "package_catalog",
                columns: table => new
                {
                    manager = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    package_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    publisher = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    moniker = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    tags = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    commands = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    versions = table.Column<List<string>>(type: "text[]", nullable: false),
                    systems = table.Column<List<string>>(type: "text[]", nullable: false),
                    origin = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_package_catalog", x => new { x.manager, x.package_id });
                });

            migrationBuilder.CreateTable(
                name: "package_configs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    rules = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    auto = table.Column<bool>(type: "boolean", nullable: false),
                    kiosk = table.Column<bool>(type: "boolean", nullable: false),
                    kiosk_remove = table.Column<bool>(type: "boolean", nullable: false),
                    run_as = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    what = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    packages_json = table.Column<string>(type: "jsonb", nullable: false),
                    tags = table.Column<List<string>>(type: "text[]", nullable: false),
                    schedule = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    times = table.Column<List<int>>(type: "integer[]", nullable: false),
                    missed = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    at_boot = table.Column<bool>(type: "boolean", nullable: false),
                    every = table.Column<int>(type: "integer", nullable: false),
                    from_boot = table.Column<bool>(type: "boolean", nullable: false),
                    once_at = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    repeat = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    days = table.Column<int>(type: "integer", nullable: false),
                    month_day = table.Column<int>(type: "integer", nullable: false),
                    month_week = table.Column<int>(type: "integer", nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    updated_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_package_configs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "package_exceptions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    package_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    rule_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_package_exceptions", x => x.id);
                    table.CheckConstraint("ck_package_exceptions_scope", "num_nonnulls(customer_id, rule_id) <= 1");
                    table.ForeignKey(
                        name: "fk_package_exceptions_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "package_feeds",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    manager = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    label = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    systems = table.Column<List<string>>(type: "text[]", nullable: false),
                    foreign = table.Column<bool>(type: "boolean", nullable: false),
                    stamp = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    count = table.Column<int>(type: "integer", nullable: false),
                    data = table.Column<byte[]>(type: "bytea", nullable: true),
                    fetched_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    checked_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    seen_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_package_feeds", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "package_jobs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    config_id = table.Column<Guid>(type: "uuid", nullable: true),
                    by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    occasion = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    package_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    from_version = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    version = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    pinned = table.Column<bool>(type: "boolean", nullable: false),
                    run_as = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    session = table.Column<int>(type: "integer", nullable: true),
                    parameters = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    custom = table.Column<bool>(type: "boolean", nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    job_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    code = table.Column<int>(type: "integer", nullable: true),
                    inner = table.Column<int>(type: "integer", nullable: true),
                    cause = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    until_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    started_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_package_jobs", x => x.id);
                    table.ForeignKey(
                        name: "fk_package_jobs_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "package_passes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    config_id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occasion = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    slot_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    until_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    scan_job_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    scan_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_package_passes", x => x.id);
                    table.ForeignKey(
                        name: "fk_package_passes_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_package_passes_package_configs_config_id",
                        column: x => x.config_id,
                        principalTable: "package_configs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_package_exceptions_customer_id",
                table: "package_exceptions",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_package_jobs_agent_id_job_id",
                table: "package_jobs",
                columns: new[] { "agent_id", "job_id" });

            migrationBuilder.CreateIndex(
                name: "ix_package_jobs_agent_id_package_id",
                table: "package_jobs",
                columns: new[] { "agent_id", "package_id" });

            migrationBuilder.CreateIndex(
                name: "ix_package_jobs_config_id_agent_id_package_id",
                table: "package_jobs",
                columns: new[] { "config_id", "agent_id", "package_id" },
                unique: true,
                filter: "state = 'skipped' AND config_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_package_jobs_source_at_utc",
                table: "package_jobs",
                columns: new[] { "source", "at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_package_jobs_state",
                table: "package_jobs",
                column: "state");

            migrationBuilder.CreateIndex(
                name: "ix_package_passes_agent_id",
                table: "package_passes",
                column: "agent_id");

            migrationBuilder.CreateIndex(
                name: "ix_package_passes_config_id_agent_id_slot_utc",
                table: "package_passes",
                columns: new[] { "config_id", "agent_id", "slot_utc" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_package_passes_slot_utc",
                table: "package_passes",
                column: "slot_utc");

            migrationBuilder.CreateIndex(
                name: "ix_package_passes_state",
                table: "package_passes",
                column: "state");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "package_catalog");

            migrationBuilder.DropTable(
                name: "package_exceptions");

            migrationBuilder.DropTable(
                name: "package_feeds");

            migrationBuilder.DropTable(
                name: "package_jobs");

            migrationBuilder.DropTable(
                name: "package_passes");

            migrationBuilder.DropTable(
                name: "package_configs");

            migrationBuilder.DropColumn(
                name: "every",
                table: "patch_policies");

            migrationBuilder.DropColumn(
                name: "from_boot",
                table: "patch_policies");
        }
    }
}
