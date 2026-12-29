using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class Library : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<bool>(
                name: "long_tables",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: true,
                oldClrType: typeof(bool),
                oldType: "boolean");

            migrationBuilder.CreateTable(
                name: "community_shares",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    local = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    entry = table.Column<Guid>(type: "uuid", nullable: false),
                    issue = table.Column<int>(type: "integer", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    git_hub_id = table.Column<long>(type: "bigint", nullable: false),
                    login = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    state = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    form_json = table.Column<string>(type: "text", nullable: false),
                    shared_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    shared_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_community_shares", x => x.id);
                    table.ForeignKey(
                        name: "fk_community_shares_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "community_sources",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    main = table.Column<bool>(type: "boolean", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    repository = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    branch = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    path = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    token = table.Column<string>(type: "text", nullable: true),
                    commit = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    checked_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    error = table.Column<string>(type: "text", nullable: true),
                    entries_json = table.Column<string>(type: "text", nullable: false),
                    wishes_json = table.Column<string>(type: "text", nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_community_sources", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "community_votes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    issue = table.Column<int>(type: "integer", nullable: false),
                    git_hub_id = table.Column<long>(type: "bigint", nullable: false),
                    kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    remote = table.Column<long>(type: "bigint", nullable: false),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_community_votes", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "condition_holds",
                columns: table => new
                {
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    value = table.Column<bool>(type: "boolean", nullable: true),
                    pending_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    pending = table.Column<bool>(type: "boolean", nullable: true),
                    flips = table.Column<int>(type: "integer", nullable: false),
                    counted_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    frozen_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_condition_holds", x => new { x.agent_id, x.key });
                    table.ForeignKey(
                        name: "fk_condition_holds_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "condition_values",
                columns: table => new
                {
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: false),
                    yes = table.Column<bool>(type: "boolean", nullable: true),
                    value = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    problem = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_condition_values", x => new { x.agent_id, x.key });
                    table.ForeignKey(
                        name: "fk_condition_values_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "git_hub_accounts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    git_hub_id = table.Column<long>(type: "bigint", nullable: false),
                    login = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    access_token = table.Column<string>(type: "text", nullable: false),
                    expires_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    refresh_token = table.Column<string>(type: "text", nullable: true),
                    refresh_expires_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    connected_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    connected_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    problem = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_git_hub_accounts", x => x.id);
                    table.ForeignKey(
                        name: "fk_git_hub_accounts_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "script_categories",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_script_categories", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "script_sources",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    repository = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    branch = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    path = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    token = table.Column<string>(type: "text", nullable: true),
                    daily = table.Column<bool>(type: "boolean", nullable: false),
                    license = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    commit = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    commit_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    files_json = table.Column<string>(type: "text", nullable: false),
                    checked_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    error = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_script_sources", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "snmp_templates",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    category = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    maker = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    device_class = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    version = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    port = table.Column<int>(type: "integer", nullable: false),
                    timeout_ms = table.Column<int>(type: "integer", nullable: false),
                    retries = table.Column<int>(type: "integer", nullable: false),
                    user = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    level = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    auth = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    privacy = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    secrets = table.Column<string>(type: "text", nullable: true),
                    items_json = table.Column<string>(type: "text", nullable: false),
                    updated_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_snmp_templates", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "workflow_digests",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workflow_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "text", nullable: false),
                    to = table.Column<string>(type: "text", nullable: false),
                    text = table.Column<string>(type: "text", nullable: false),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    due_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_workflow_digests", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "workflow_marks",
                columns: table => new
                {
                    key = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    json = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_workflow_marks", x => x.key);
                });

            migrationBuilder.CreateTable(
                name: "workflow_notices",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "text", nullable: false),
                    text = table.Column<string>(type: "text", nullable: false),
                    link = table.Column<string>(type: "text", nullable: false),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    read_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_workflow_notices", x => x.id);
                    table.ForeignKey(
                        name: "fk_workflow_notices_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "workflow_records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    device_id = table.Column<Guid>(type: "uuid", nullable: true),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    device = table.Column<string>(type: "text", nullable: false),
                    place = table.Column<string>(type: "text", nullable: false),
                    by = table.Column<string>(type: "text", nullable: false),
                    text = table.Column<string>(type: "text", nullable: false),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_workflow_records", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "workflows",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "text", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    tags = table.Column<List<string>>(type: "text[]", nullable: false),
                    definition_json = table.Column<string>(type: "text", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: true),
                    hook_hash = table.Column<byte[]>(type: "bytea", nullable: true),
                    hook_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    minutes = table.Column<int>(type: "integer", nullable: false),
                    @unchecked = table.Column<bool>(name: "unchecked", type: "boolean", nullable: false),
                    origin = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    next_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    problem = table.Column<string>(type: "text", nullable: true),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    updated_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_workflows", x => x.id);
                    table.ForeignKey(
                        name: "fk_workflows_users_owner_id",
                        column: x => x.owner_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "community_imports",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    local = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: true),
                    entry = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    entry_json = table.Column<string>(type: "text", nullable: false),
                    mark = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    before_json = table.Column<string>(type: "text", nullable: true),
                    before_entry_json = table.Column<string>(type: "text", nullable: true),
                    before_version = table.Column<int>(type: "integer", nullable: false),
                    imported_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    imported_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_community_imports", x => x.id);
                    table.ForeignKey(
                        name: "fk_community_imports_community_sources_source_id",
                        column: x => x.source_id,
                        principalTable: "community_sources",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "workflow_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workflow_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: true),
                    network = table.Column<bool>(type: "boolean", nullable: false),
                    device = table.Column<string>(type: "text", nullable: false),
                    place = table.Column<string>(type: "text", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    trigger = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: true),
                    state = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    branch = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    plan_json = table.Column<string>(type: "text", nullable: false),
                    data_json = table.Column<string>(type: "text", nullable: false),
                    log_json = table.Column<string>(type: "text", nullable: false),
                    wake_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    chain = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    message = table.Column<string>(type: "text", nullable: false),
                    minutes = table.Column<int>(type: "integer", nullable: false),
                    started_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_workflow_runs", x => x.id);
                    table.ForeignKey(
                        name: "fk_workflow_runs_workflows_workflow_id",
                        column: x => x.workflow_id,
                        principalTable: "workflows",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "workflow_versions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workflow_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    definition_json = table.Column<string>(type: "text", nullable: false),
                    note = table.Column<string>(type: "text", nullable: false),
                    saved_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    saved_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_workflow_versions", x => x.id);
                    table.ForeignKey(
                        name: "fk_workflow_versions_workflows_workflow_id",
                        column: x => x.workflow_id,
                        principalTable: "workflows",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "script_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    script_id = table.Column<Guid>(type: "uuid", nullable: true),
                    number = table.Column<int>(type: "integer", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    occasion = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    actor = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    check_id = table.Column<Guid>(type: "uuid", nullable: true),
                    result_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    values_json = table.Column<string>(type: "text", nullable: false),
                    seconds = table.Column<int>(type: "integer", nullable: false),
                    started_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    message = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    exit_code = table.Column<int>(type: "integer", nullable: true),
                    output = table.Column<string>(type: "text", nullable: false),
                    errors = table.Column<string>(type: "text", nullable: false),
                    problem = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    trouble = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    program = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    milliseconds = table.Column<long>(type: "bigint", nullable: false),
                    timed_out = table.Column<bool>(type: "boolean", nullable: false),
                    truncated = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_script_runs", x => x.id);
                    table.ForeignKey(
                        name: "fk_script_runs_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "script_versions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    script_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    definition_json = table.Column<string>(type: "text", nullable: false),
                    hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    commit = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    commit_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    released_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    released_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_script_versions", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "scripts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    category_id = table.Column<Guid>(type: "uuid", nullable: true),
                    for_checks = table.Column<bool>(type: "boolean", nullable: false),
                    for_jobs = table.Column<bool>(type: "boolean", nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: true),
                    origin = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    origin_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    path = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    license = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    author = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    current_id = table.Column<Guid>(type: "uuid", nullable: true),
                    released_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    updated_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_scripts", x => x.id);
                    table.ForeignKey(
                        name: "fk_scripts_script_categories_category_id",
                        column: x => x.category_id,
                        principalTable: "script_categories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_scripts_script_sources_source_id",
                        column: x => x.source_id,
                        principalTable: "script_sources",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_scripts_script_versions_current_id",
                        column: x => x.current_id,
                        principalTable: "script_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_scripts_script_versions_released_id",
                        column: x => x.released_id,
                        principalTable: "script_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_community_imports_entry",
                table: "community_imports",
                column: "entry");

            migrationBuilder.CreateIndex(
                name: "ix_community_imports_kind_local",
                table: "community_imports",
                columns: new[] { "kind", "local" });

            migrationBuilder.CreateIndex(
                name: "ix_community_imports_source_id",
                table: "community_imports",
                column: "source_id");

            migrationBuilder.CreateIndex(
                name: "ix_community_shares_kind_local",
                table: "community_shares",
                columns: new[] { "kind", "local" });

            migrationBuilder.CreateIndex(
                name: "ix_community_shares_user_id",
                table: "community_shares",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_community_votes_issue_git_hub_id_kind",
                table: "community_votes",
                columns: new[] { "issue", "git_hub_id", "kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_git_hub_accounts_user_id",
                table: "git_hub_accounts",
                column: "user_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_script_categories_name",
                table: "script_categories",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_script_runs_agent_id_started_utc",
                table: "script_runs",
                columns: new[] { "agent_id", "started_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_script_runs_check_id_agent_id_result_utc",
                table: "script_runs",
                columns: new[] { "check_id", "agent_id", "result_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_script_runs_script_id",
                table: "script_runs",
                column: "script_id");

            migrationBuilder.CreateIndex(
                name: "ix_script_runs_started_utc",
                table: "script_runs",
                column: "started_utc");

            migrationBuilder.CreateIndex(
                name: "ix_script_versions_script_id_number",
                table: "script_versions",
                columns: new[] { "script_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_scripts_category_id",
                table: "scripts",
                column: "category_id");

            migrationBuilder.CreateIndex(
                name: "ix_scripts_current_id",
                table: "scripts",
                column: "current_id");

            migrationBuilder.CreateIndex(
                name: "ix_scripts_key",
                table: "scripts",
                column: "key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_scripts_name",
                table: "scripts",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_scripts_released_id",
                table: "scripts",
                column: "released_id");

            migrationBuilder.CreateIndex(
                name: "ix_scripts_source_id",
                table: "scripts",
                column: "source_id");

            migrationBuilder.CreateIndex(
                name: "ix_snmp_templates_name",
                table: "snmp_templates",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_workflow_digests_due_utc",
                table: "workflow_digests",
                column: "due_utc");

            migrationBuilder.CreateIndex(
                name: "ix_workflow_notices_user_id_at_utc",
                table: "workflow_notices",
                columns: new[] { "user_id", "at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_workflow_records_at_utc",
                table: "workflow_records",
                column: "at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_workflow_runs_device_id_started_utc",
                table: "workflow_runs",
                columns: new[] { "device_id", "started_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_workflow_runs_parent_id",
                table: "workflow_runs",
                column: "parent_id");

            migrationBuilder.CreateIndex(
                name: "ix_workflow_runs_wake_utc",
                table: "workflow_runs",
                column: "wake_utc",
                filter: "finished_utc IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_workflow_runs_workflow_id_started_utc",
                table: "workflow_runs",
                columns: new[] { "workflow_id", "started_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_workflow_versions_workflow_id_number",
                table: "workflow_versions",
                columns: new[] { "workflow_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_workflows_owner_id",
                table: "workflows",
                column: "owner_id");

            migrationBuilder.AddForeignKey(
                name: "fk_script_runs_scripts_script_id",
                table: "script_runs",
                column: "script_id",
                principalTable: "scripts",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "fk_script_versions_scripts_script_id",
                table: "script_versions",
                column: "script_id",
                principalTable: "scripts",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            // „Volle Länge“ ist jetzt die Vorgabe für alle. Wer „Bis zum Bildschirmrand“ selbst gewählt hat, behält es.
            migrationBuilder.Sql("""
                UPDATE users u SET long_tables = TRUE WHERE NOT u.long_tables AND NOT EXISTS
                    (SELECT 1 FROM audit_log a WHERE a.user_id = u.id AND a.action = 'account.profile' AND a.details LIKE '%Tabellen bis zum Bildschirmrand%');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_script_versions_scripts_script_id",
                table: "script_versions");

            migrationBuilder.DropTable(
                name: "community_imports");

            migrationBuilder.DropTable(
                name: "community_shares");

            migrationBuilder.DropTable(
                name: "community_votes");

            migrationBuilder.DropTable(
                name: "condition_holds");

            migrationBuilder.DropTable(
                name: "condition_values");

            migrationBuilder.DropTable(
                name: "git_hub_accounts");

            migrationBuilder.DropTable(
                name: "script_runs");

            migrationBuilder.DropTable(
                name: "snmp_templates");

            migrationBuilder.DropTable(
                name: "workflow_digests");

            migrationBuilder.DropTable(
                name: "workflow_marks");

            migrationBuilder.DropTable(
                name: "workflow_notices");

            migrationBuilder.DropTable(
                name: "workflow_records");

            migrationBuilder.DropTable(
                name: "workflow_runs");

            migrationBuilder.DropTable(
                name: "workflow_versions");

            migrationBuilder.DropTable(
                name: "community_sources");

            migrationBuilder.DropTable(
                name: "workflows");

            migrationBuilder.DropTable(
                name: "scripts");

            migrationBuilder.DropTable(
                name: "script_categories");

            migrationBuilder.DropTable(
                name: "script_sources");

            migrationBuilder.DropTable(
                name: "script_versions");

            migrationBuilder.AlterColumn<bool>(
                name: "long_tables",
                table: "users",
                type: "boolean",
                nullable: false,
                oldClrType: typeof(bool),
                oldType: "boolean",
                oldDefaultValue: true);
        }
    }
}
