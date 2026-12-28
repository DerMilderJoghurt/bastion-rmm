using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class OneRowTabsAll : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // „Aus“ heißt seit diesem Stand etwas anderes: Der Rest steht unter „Mehr“. Wer es ausgeschaltet hat, wollte genau das nicht.
            migrationBuilder.Sql("UPDATE users SET one_row_tabs = TRUE;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
