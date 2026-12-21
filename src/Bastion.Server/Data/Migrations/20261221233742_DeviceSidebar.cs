using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class DeviceSidebar : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "contact_user_id",
                table: "agents",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "health_json",
                table: "agents",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_agents_contact_user_id",
                table: "agents",
                column: "contact_user_id");

            migrationBuilder.AddForeignKey(
                name: "fk_agents_users_contact_user_id",
                table: "agents",
                column: "contact_user_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_agents_users_contact_user_id",
                table: "agents");

            migrationBuilder.DropIndex(
                name: "ix_agents_contact_user_id",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "contact_user_id",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "health_json",
                table: "agents");
        }
    }
}
