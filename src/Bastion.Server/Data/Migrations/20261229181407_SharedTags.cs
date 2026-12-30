using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class SharedTags : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "shared",
                table: "tags",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Was bisher in den Einstellungen angelegt wurde, steht im Protokoll.
            migrationBuilder.Sql("UPDATE tags SET shared = true WHERE EXISTS (SELECT 1 FROM audit_log a WHERE a.action = 'tag.create' AND lower(a.target) = 'tag „' || tags.key || '“');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "shared",
                table: "tags");
        }
    }
}
