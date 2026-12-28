using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class Patching : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "client",
                table: "update_events",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "kb",
                table: "update_events",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "minor",
                table: "update_events",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "reason",
                table: "update_events",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "patch_state",
                table: "agents",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "patch_blocks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    criterion = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    value = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    effect = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    rule_id = table.Column<Guid>(type: "uuid", nullable: true),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    comment = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_patch_blocks", x => x.id);
                    table.CheckConstraint("ck_patch_blocks_scope", "num_nonnulls(customer_id, rule_id) <= 1");
                    table.ForeignKey(
                        name: "fk_patch_blocks_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "patch_categories",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    category_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    severity = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    delay_days = table.Column<int>(type: "integer", nullable: false),
                    seen_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_patch_categories", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "patch_plans",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    update_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    kb = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    due_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    restart = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_patch_plans", x => x.id);
                    table.ForeignKey(
                        name: "fk_patch_plans_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "patch_policies",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    rules = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    priority = table.Column<int>(type: "integer", nullable: false),
                    mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    approvals_json = table.Column<string>(type: "jsonb", nullable: false),
                    office = table.Column<bool>(type: "boolean", nullable: false),
                    schedule = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    times = table.Column<List<int>>(type: "integer[]", nullable: false),
                    missed = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    at_boot = table.Column<bool>(type: "boolean", nullable: false),
                    repeat = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    days = table.Column<int>(type: "integer", nullable: false),
                    month_day = table.Column<int>(type: "integer", nullable: false),
                    month_week = table.Column<int>(type: "integer", nullable: false),
                    restart = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    postpone = table.Column<bool>(type: "boolean", nullable: false),
                    asks = table.Column<int>(type: "integer", nullable: false),
                    ask_every = table.Column<int>(type: "integer", nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    updated_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_patch_policies", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "patch_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_id = table.Column<Guid>(type: "uuid", nullable: true),
                    by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    occasion = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    slot_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    until_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    job_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    started_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    restart = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    restart_state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    restart_job_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    restart_message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_patch_runs", x => x.id);
                    table.ForeignKey(
                        name: "fk_patch_runs_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "patch_items",
                columns: table => new
                {
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    update_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    kb = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    code = table.Column<int>(type: "integer", nullable: true),
                    message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_patch_items", x => new { x.run_id, x.update_id });
                    table.ForeignKey(
                        name: "fk_patch_items_patch_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "patch_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_patch_blocks_customer_id",
                table: "patch_blocks",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_patch_categories_category_id",
                table: "patch_categories",
                column: "category_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_patch_plans_agent_id_update_id",
                table: "patch_plans",
                columns: new[] { "agent_id", "update_id" },
                unique: true,
                filter: "state = 'planned'");

            migrationBuilder.CreateIndex(
                name: "ix_patch_plans_state_due_utc",
                table: "patch_plans",
                columns: new[] { "state", "due_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_patch_runs_agent_id_job_id",
                table: "patch_runs",
                columns: new[] { "agent_id", "job_id" });

            migrationBuilder.CreateIndex(
                name: "ix_patch_runs_agent_id_slot_utc",
                table: "patch_runs",
                columns: new[] { "agent_id", "slot_utc" },
                unique: true,
                filter: "policy_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_patch_runs_started_utc",
                table: "patch_runs",
                column: "started_utc");

            migrationBuilder.CreateIndex(
                name: "ix_patch_runs_state",
                table: "patch_runs",
                column: "state");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "patch_blocks");

            migrationBuilder.DropTable(
                name: "patch_categories");

            migrationBuilder.DropTable(
                name: "patch_items");

            migrationBuilder.DropTable(
                name: "patch_plans");

            migrationBuilder.DropTable(
                name: "patch_policies");

            migrationBuilder.DropTable(
                name: "patch_runs");

            migrationBuilder.DropColumn(
                name: "client",
                table: "update_events");

            migrationBuilder.DropColumn(
                name: "kb",
                table: "update_events");

            migrationBuilder.DropColumn(
                name: "minor",
                table: "update_events");

            migrationBuilder.DropColumn(
                name: "reason",
                table: "update_events");

            migrationBuilder.DropColumn(
                name: "patch_state",
                table: "agents");
        }
    }
}
