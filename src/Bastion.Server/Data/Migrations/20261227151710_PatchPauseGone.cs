using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class PatchPauseGone : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // „Windows-Updates pausieren“ gibt es nicht mehr. Wer es gewählt hatte, bekommt Windows zurück, wie es vorher eingestellt war.
            migrationBuilder.Sql("UPDATE patch_policies SET mode = 'windows' WHERE mode = 'none';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
