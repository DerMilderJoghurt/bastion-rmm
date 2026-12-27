using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class TemplatesEditable : Migration
    {
        /// <summary>Bisher wurden mitgelieferte Vorlagen in eigene kopiert. Wer das getan hat, sähe sie sonst zweimal: Die Kopie gilt jetzt als angepasste mitgelieferte.</summary>
        private static readonly (string Table, string Id, string German, string English)[] Copied =
        [
            ("firewall_templates", "29971fb4-f49f-80d1-b407-247ca2a8b8ac", "Bekannte Angreifer sperren", "Block known attackers"),
            ("firewall_templates", "f930668a-9787-36c9-718e-2b83298c6453", "Nur den DNS-Server der Firewall erlauben", "Only allow the firewall's DNS server"),
            ("firewall_templates", "5a560c1e-34da-0d1f-7296-aef97e1f9b54", "DNS verschlüsselt abfragen", "Query DNS encrypted"),
            ("firewall_templates", "98b30fb1-6594-1de3-94fd-cab43cc8910b", "Private Netze als Alias", "Private networks as an alias"),
            ("firewall_templates", "98153003-17c2-c96b-0a52-3ac5995226e0", "Portfreigabe", "Port forwarding"),
            ("mikrotik_templates", "7619ad35-c7b5-52e8-1585-e7eeefca3f81", "Unsichere Dienste ausschalten", "Turn off insecure services"),
            ("mikrotik_templates", "a96c180d-d025-5ae7-23e3-5e251810b4af", "Zeitserver und Zeitzone", "Time server and time zone"),
            ("mikrotik_templates", "2fbccb90-5956-d6e2-a0ec-16fda97f2448", "Grundschutz der Firewall", "Basic firewall protection"),
            ("mikrotik_templates", "1ef0270e-3cc9-0987-7639-6515476004c6", "Gäste-Portal", "Guest portal"),
            ("mikrotik_templates", "65ee33f7-44b0-8ef6-b92d-d11967738f73", "Protokoll an einen Syslog-Server", "Log to a syslog server"),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "hint",
                table: "templates",
                type: "character varying(500)",
                maxLength: 500,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(300)",
                oldMaxLength: 300);

            migrationBuilder.AddColumn<bool>(
                name: "gone",
                table: "mikrotik_templates",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "gone",
                table: "firewall_templates",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            foreach (var (table, id, german, english) in Copied)
                migrationBuilder.Sql($"UPDATE {table} SET id = '{id}' WHERE id = (SELECT id FROM {table} WHERE lower(name) IN (lower('{german}'), lower('{english.Replace("'", "''")}')) ORDER BY updated_utc DESC LIMIT 1);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM firewall_templates WHERE gone; DELETE FROM mikrotik_templates WHERE gone; DELETE FROM templates WHERE kind = 'command'; UPDATE templates SET hint = left(hint, 300);");
            migrationBuilder.DropColumn(
                name: "gone",
                table: "mikrotik_templates");

            migrationBuilder.DropColumn(
                name: "gone",
                table: "firewall_templates");

            migrationBuilder.AlterColumn<string>(
                name: "hint",
                table: "templates",
                type: "character varying(300)",
                maxLength: 300,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(500)",
                oldMaxLength: 500);
        }
    }
}
