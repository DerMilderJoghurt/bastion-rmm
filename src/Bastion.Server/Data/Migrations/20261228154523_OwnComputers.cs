using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class OwnComputers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "claimed_utc",
                table: "install_tokens",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "enrolled_agent_id",
                table: "install_tokens",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "enrolled_utc",
                table: "install_tokens",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "owner_user_id",
                table: "install_tokens",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "user_connects",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    system = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    key_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    setup_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_used_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_connects", x => x.id);
                    table.ForeignKey(
                        name: "fk_user_connects_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_install_tokens_enrolled_agent_id",
                table: "install_tokens",
                column: "enrolled_agent_id");

            migrationBuilder.CreateIndex(
                name: "ix_install_tokens_owner_user_id",
                table: "install_tokens",
                column: "owner_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_user_connects_setup_id",
                table: "user_connects",
                column: "setup_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_user_connects_user_id_key_hash",
                table: "user_connects",
                columns: new[] { "user_id", "key_hash" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_install_tokens_agents_enrolled_agent_id",
                table: "install_tokens",
                column: "enrolled_agent_id",
                principalTable: "agents",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "fk_install_tokens_users_owner_user_id",
                table: "install_tokens",
                column: "owner_user_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_install_tokens_agents_enrolled_agent_id",
                table: "install_tokens");

            migrationBuilder.DropForeignKey(
                name: "fk_install_tokens_users_owner_user_id",
                table: "install_tokens");

            migrationBuilder.DropTable(
                name: "user_connects");

            migrationBuilder.DropIndex(
                name: "ix_install_tokens_enrolled_agent_id",
                table: "install_tokens");

            migrationBuilder.DropIndex(
                name: "ix_install_tokens_owner_user_id",
                table: "install_tokens");

            migrationBuilder.DropColumn(
                name: "claimed_utc",
                table: "install_tokens");

            migrationBuilder.DropColumn(
                name: "enrolled_agent_id",
                table: "install_tokens");

            migrationBuilder.DropColumn(
                name: "enrolled_utc",
                table: "install_tokens");

            migrationBuilder.DropColumn(
                name: "owner_user_id",
                table: "install_tokens");
        }
    }
}
