using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class DirectoryRights : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Die AD-Benutzer standen bisher im Reiter „Benutzer“ und ziehen zu „Active Directory“ um. Wer sie sehen bzw. ihr Kennwort setzen durfte, darf das weiter. Alles andere ist neu und hat erst einmal nur der Vollzugriff.
            migrationBuilder.Sql("""
                INSERT INTO permission_grants (id, user_id, role_id, permission, customer_id)
                SELECT gen_random_uuid(), g.user_id, g.role_id, m.neu, g.customer_id
                FROM permission_grants g JOIN (VALUES ('localusers.view', 'ad.view'), ('localusers.password', 'ad.password')) AS m(alt, neu) ON g.permission = m.alt
                WHERE NOT EXISTS (SELECT 1 FROM permission_grants x WHERE x.permission = m.neu AND x.user_id IS NOT DISTINCT FROM g.user_id AND x.role_id IS NOT DISTINCT FROM g.role_id AND x.customer_id IS NOT DISTINCT FROM g.customer_id);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM permission_grants WHERE permission LIKE 'ad.%' OR permission LIKE 'entra.%';");
        }
    }
}
