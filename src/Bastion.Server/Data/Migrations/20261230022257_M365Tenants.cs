using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class M365Tenants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_checks_owner",
                table: "checks");

            migrationBuilder.AddColumn<bool>(
                name: "cloud",
                table: "notify_deliveries",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "m365_tenant_id",
                table: "checks",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "m365_tenants",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    directory = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    organization = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    domain = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    app = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    service = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    secret = table.Column<string>(type: "text", nullable: false),
                    secret_until = table.Column<DateOnly>(type: "date", nullable: true),
                    exchange = table.Column<bool>(type: "boolean", nullable: false),
                    interval_hours = table.Column<int>(type: "integer", nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    connected_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    connected_as = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    read_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    error_since_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_m365_tenants", x => x.id);
                    table.ForeignKey(
                        name: "fk_m365_tenants_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "m365_areas",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    data_json = table.Column<string>(type: "jsonb", nullable: false),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tried_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    problem = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_m365_areas", x => new { x.tenant_id, x.kind });
                    table.ForeignKey(
                        name: "fk_m365_areas_m365_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "m365_tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_checks_m365tenant_id",
                table: "checks",
                column: "m365_tenant_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_checks_owner",
                table: "checks",
                sql: "num_nonnulls(agent_id, network_device_id, m365_tenant_id, package_id) = 1");

            migrationBuilder.CreateIndex(
                name: "ix_m365_tenants_customer_id",
                table: "m365_tenants",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_m365_tenants_directory",
                table: "m365_tenants",
                column: "directory",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_checks_m365_tenants_m365_tenant_id",
                table: "checks",
                column: "m365_tenant_id",
                principalTable: "m365_tenants",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_checks_m365_tenants_m365_tenant_id",
                table: "checks");

            migrationBuilder.DropTable(
                name: "m365_areas");

            migrationBuilder.DropTable(
                name: "m365_tenants");

            migrationBuilder.DropIndex(
                name: "ix_checks_m365tenant_id",
                table: "checks");

            migrationBuilder.DropCheckConstraint(
                name: "ck_checks_owner",
                table: "checks");

            migrationBuilder.DropColumn(
                name: "cloud",
                table: "notify_deliveries");

            migrationBuilder.DropColumn(
                name: "m365_tenant_id",
                table: "checks");

            migrationBuilder.AddCheckConstraint(
                name: "ck_checks_owner",
                table: "checks",
                sql: "num_nonnulls(agent_id, network_device_id, package_id) = 1");
        }
    }
}
