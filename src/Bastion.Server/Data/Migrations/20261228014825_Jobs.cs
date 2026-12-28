using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class Jobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "jobs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    options_json = table.Column<string>(type: "jsonb", nullable: false),
                    rules = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    devices = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    schedule = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    times = table.Column<List<int>>(type: "integer[]", nullable: false),
                    repeat = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    days = table.Column<int>(type: "integer", nullable: false),
                    month_day = table.Column<int>(type: "integer", nullable: false),
                    month_week = table.Column<int>(type: "integer", nullable: false),
                    month = table.Column<int>(type: "integer", nullable: false),
                    every = table.Column<int>(type: "integer", nullable: false),
                    from_boot = table.Column<bool>(type: "boolean", nullable: false),
                    once_at = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    first_at = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    window_from = table.Column<int>(type: "integer", nullable: true),
                    window_to = table.Column<int>(type: "integer", nullable: true),
                    at_boot = table.Column<bool>(type: "boolean", nullable: false),
                    boot_delay = table.Column<int>(type: "integer", nullable: true),
                    catch_up = table.Column<int>(type: "integer", nullable: false),
                    alarm = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    retry_minutes = table.Column<int>(type: "integer", nullable: false),
                    plan_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    updated_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    cancelled_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelled_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_jobs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "job_alarms",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    level = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    started_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ended_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    end_reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    handled_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    handled_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    handled_note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    snooze_until_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_alarms", x => x.id);
                    table.ForeignKey(
                        name: "fk_job_alarms_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_job_alarms_jobs_job_id",
                        column: x => x.job_id,
                        principalTable: "jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "job_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    occasion = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    slot_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    due_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    until_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    started_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    finished_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    late = table.Column<bool>(type: "boolean", nullable: false),
                    attempt = table.Column<int>(type: "integer", nullable: false),
                    message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    log = table.Column<string>(type: "text", nullable: false),
                    output = table.Column<string>(type: "text", nullable: false),
                    code = table.Column<int>(type: "integer", nullable: true),
                    errors = table.Column<string>(type: "text", nullable: false),
                    ack_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ack_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    ack_note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    step_json = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_runs", x => x.id);
                    table.ForeignKey(
                        name: "fk_job_runs_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_job_runs_jobs_job_id",
                        column: x => x.job_id,
                        principalTable: "jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_job_alarms_agent_id",
                table: "job_alarms",
                column: "agent_id");

            migrationBuilder.CreateIndex(
                name: "ix_job_alarms_open",
                table: "job_alarms",
                columns: new[] { "job_id", "agent_id" },
                unique: true,
                filter: "ended_utc IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_job_alarms_started_utc",
                table: "job_alarms",
                column: "started_utc");

            migrationBuilder.CreateIndex(
                name: "ix_job_runs_agent_id_slot_utc",
                table: "job_runs",
                columns: new[] { "agent_id", "slot_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_job_runs_job_id_agent_id_slot_utc",
                table: "job_runs",
                columns: new[] { "job_id", "agent_id", "slot_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_job_runs_open",
                table: "job_runs",
                columns: new[] { "job_id", "agent_id" },
                unique: true,
                filter: "state IN ('waiting', 'running')");

            migrationBuilder.CreateIndex(
                name: "ix_job_runs_slot_utc",
                table: "job_runs",
                column: "slot_utc");

            migrationBuilder.CreateIndex(
                name: "ix_job_runs_state_open",
                table: "job_runs",
                column: "state",
                filter: "state IN ('waiting', 'running')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "job_alarms");

            migrationBuilder.DropTable(
                name: "job_runs");

            migrationBuilder.DropTable(
                name: "jobs");
        }
    }
}
