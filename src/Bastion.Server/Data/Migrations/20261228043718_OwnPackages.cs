using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class OwnPackages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "own_packages",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    slug = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    installed_as = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    found_names = table.Column<List<string>>(type: "text[]", nullable: false),
                    unlisted = table.Column<bool>(type: "boolean", nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    updated_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_own_packages", x => x.id);
                    table.ForeignKey(
                        name: "fk_own_packages_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "own_stores",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    standard = table.Column<bool>(type: "boolean", nullable: false),
                    settings_json = table.Column<string>(type: "jsonb", nullable: false),
                    secret = table.Column<string>(type: "text", nullable: true),
                    tested_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    free_bytes = table.Column<long>(type: "bigint", nullable: true),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_own_stores", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "own_installs",
                columns: table => new
                {
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    package_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    shown = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_own_installs", x => new { x.agent_id, x.package_id });
                    table.ForeignKey(
                        name: "fk_own_installs_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_own_installs_own_packages_package_id",
                        column: x => x.package_id,
                        principalTable: "own_packages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "own_versions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    package_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    mark = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    publisher = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    signer = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    arch = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    product_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    upgrade_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    shown = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    install_args = table.Column<string>(type: "text", nullable: false),
                    uninstall_args = table.Column<string>(type: "text", nullable: false),
                    timeout_minutes = table.Column<int>(type: "integer", nullable: false),
                    codes_json = table.Column<string>(type: "jsonb", nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    released_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    released_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    test_job_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_own_versions", x => x.id);
                    table.ForeignKey(
                        name: "fk_own_versions_own_packages_package_id",
                        column: x => x.package_id,
                        principalTable: "own_packages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "own_files",
                columns: table => new
                {
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    size = table.Column<long>(type: "bigint", nullable: false),
                    store_id = table.Column<Guid>(type: "uuid", nullable: true),
                    move_to = table.Column<Guid>(type: "uuid", nullable: true),
                    error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    tries = table.Column<int>(type: "integer", nullable: false),
                    tried_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_own_files", x => x.sha256);
                    table.ForeignKey(
                        name: "fk_own_files_own_stores_move_to",
                        column: x => x.move_to,
                        principalTable: "own_stores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_own_files_own_stores_store_id",
                        column: x => x.store_id,
                        principalTable: "own_stores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "own_version_files",
                columns: table => new
                {
                    version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_own_version_files", x => new { x.version_id, x.position });
                    table.ForeignKey(
                        name: "fk_own_version_files_own_files_sha256",
                        column: x => x.sha256,
                        principalTable: "own_files",
                        principalColumn: "sha256",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_own_version_files_own_versions_version_id",
                        column: x => x.version_id,
                        principalTable: "own_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_own_files_move_to",
                table: "own_files",
                column: "move_to");

            migrationBuilder.CreateIndex(
                name: "ix_own_files_store_id",
                table: "own_files",
                column: "store_id");

            migrationBuilder.CreateIndex(
                name: "ix_own_installs_package_id",
                table: "own_installs",
                column: "package_id");

            migrationBuilder.CreateIndex(
                name: "ix_own_packages_customer_id",
                table: "own_packages",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_own_packages_slug",
                table: "own_packages",
                column: "slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_own_stores_standard",
                table: "own_stores",
                column: "standard",
                unique: true,
                filter: "standard");

            migrationBuilder.CreateIndex(
                name: "ix_own_version_files_sha256",
                table: "own_version_files",
                column: "sha256");

            migrationBuilder.CreateIndex(
                name: "ix_own_versions_package_id_version",
                table: "own_versions",
                columns: new[] { "package_id", "version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "own_installs");

            migrationBuilder.DropTable(
                name: "own_version_files");

            migrationBuilder.DropTable(
                name: "own_files");

            migrationBuilder.DropTable(
                name: "own_versions");

            migrationBuilder.DropTable(
                name: "own_stores");

            migrationBuilder.DropTable(
                name: "own_packages");
        }
    }
}
