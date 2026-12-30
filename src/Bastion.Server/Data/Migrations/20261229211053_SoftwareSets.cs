using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class SoftwareSets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "set_id",
                table: "package_configs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "mask_json",
                table: "ai_chats",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "software_sets",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    items_json = table.Column<string>(type: "jsonb", nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    updated_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_software_sets", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_package_configs_set_id",
                table: "package_configs",
                column: "set_id");

            migrationBuilder.CreateIndex(
                name: "ix_software_sets_name",
                table: "software_sets",
                column: "name",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_package_configs_software_sets_set_id",
                table: "package_configs",
                column: "set_id",
                principalTable: "software_sets",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_package_configs_software_sets_set_id",
                table: "package_configs");

            migrationBuilder.DropTable(
                name: "software_sets");

            migrationBuilder.DropIndex(
                name: "ix_package_configs_set_id",
                table: "package_configs");

            migrationBuilder.DropColumn(
                name: "set_id",
                table: "package_configs");

            migrationBuilder.DropColumn(
                name: "mask_json",
                table: "ai_chats");
        }
    }
}
