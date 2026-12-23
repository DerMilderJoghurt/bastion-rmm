using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class ScanCancel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "cancelled_utc",
                table: "vuln_scans",
                type: "timestamp with time zone",
                nullable: true);
            // Ab 0.70.0 liest Bastion auch die Updates (KB) zu .NET, Office, Exchange und SQL Server. Dafür lädt es die Listen von Microsoft noch einmal.
            migrationBuilder.Sql("update vuln_feeds set state = null, fetched_utc = null where key like 'msrc:%';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "cancelled_utc",
                table: "vuln_scans");
        }
    }
}
