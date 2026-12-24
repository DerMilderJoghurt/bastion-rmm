using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class Inheritance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(
                name: "inherited_tags",
                table: "sites",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'::text[]");

            migrationBuilder.AddColumn<string[]>(
                name: "tags",
                table: "sites",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'::text[]");

            migrationBuilder.AddColumn<string[]>(
                name: "inherited_tags",
                table: "customers",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'::text[]");

            migrationBuilder.AddColumn<List<string>>(
                name: "inherit_to",
                table: "custom_fields",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'::text[]");

            // Vorhandene Felder vererben weiter wie bisher: der Wert vom Kunden und Standort steht auch an den Geräten.
            migrationBuilder.Sql("UPDATE custom_fields SET inherit_to = coalesce((SELECT array_agg(t) FROM unnest(targets) t WHERE t <> 'customer'), '{}')");

            migrationBuilder.AddColumn<string>(
                name: "only_json",
                table: "custom_fields",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<List<string>>(
                name: "inherited_tags",
                table: "assignment_rules",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'::text[]");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "inherited_tags",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "tags",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "inherited_tags",
                table: "customers");

            migrationBuilder.DropColumn(
                name: "inherit_to",
                table: "custom_fields");

            migrationBuilder.DropColumn(
                name: "only_json",
                table: "custom_fields");

            migrationBuilder.DropColumn(
                name: "inherited_tags",
                table: "assignment_rules");
        }
    }
}
