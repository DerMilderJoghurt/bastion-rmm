using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class AuditResults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "audit_views_json",
                table: "users",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "agent_id",
                table: "audit_log",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "customer_id",
                table: "audit_log",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "customer_name",
                table: "audit_log",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "error",
                table: "audit_log",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "job_id",
                table: "audit_log",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "success",
                table: "audit_log",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "target_id",
                table: "audit_log",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "target_type",
                table: "audit_log",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "ix_audit_log_agent_id",
                table: "audit_log",
                column: "agent_id");

            migrationBuilder.CreateIndex(
                name: "ix_audit_log_customer_id",
                table: "audit_log",
                column: "customer_id");

            // Alte Einträge ergänzen, soweit es eindeutig geht: Art des Ziels, Gerät und Kunde über den Namen, Ergebnis aus Aktion und Text.
            migrationBuilder.Sql("""
                UPDATE audit_log SET success = TRUE, target_type = CASE split_part(action, '.', 1)
                    WHEN 'login' THEN 'user' WHEN 'logout' THEN 'user' WHEN 'account' THEN 'user' WHEN 'user' THEN 'user'
                    WHEN 'setup' THEN 'user' WHEN 'bootstrap' THEN 'user' WHEN 'recover' THEN 'user'
                    WHEN 'permissions' THEN CASE WHEN target LIKE 'Gruppe %' THEN 'group' ELSE 'user' END
                    WHEN 'group' THEN 'group' WHEN 'customer' THEN 'customer' WHEN 'site' THEN 'site' WHEN 'assignment' THEN 'assignment'
                    WHEN 'customfield' THEN 'customfield' WHEN 'install' THEN 'token' ELSE 'device' END;

                UPDATE audit_log l SET agent_id = a.id
                    FROM (SELECT min(id::text)::uuid AS id, hostname FROM agents GROUP BY hostname HAVING count(*) = 1) a
                    WHERE l.target_type = 'device' AND l.target = a.hostname;
                UPDATE audit_log l SET customer_id = c.id, customer_name = left(c.name, 200)
                    FROM agents a JOIN sites s ON s.id = a.site_id JOIN customers c ON c.id = s.customer_id WHERE l.agent_id = a.id;
                UPDATE audit_log l SET customer_id = c.id, target_id = c.id, customer_name = left(c.name, 200)
                    FROM (SELECT min(id::text)::uuid AS id, name FROM customers GROUP BY name HAVING count(*) = 1) c
                    WHERE l.target_type = 'customer' AND l.target = c.name;

                UPDATE audit_log SET success = FALSE, error = CASE action
                        WHEN 'login.locked' THEN 'Zu viele Fehlversuche' WHEN 'login.2fa.failed' THEN 'Zweiter Faktor falsch'
                        ELSE COALESCE(NULLIF(details, ''), 'Benutzername oder Passwort falsch') END,
                    details = CASE action WHEN 'login.failed' THEN '' ELSE details END
                    WHERE action IN ('login.failed', 'login.locked', 'login.2fa.failed');
                -- Bisher stand die Fehlermeldung hinter „ – “ im Text.
                UPDATE audit_log SET success = FALSE, error = left(substring(details FROM position(' – ' IN details) + 3), 1000), details = left(details, position(' – ' IN details) - 1)
                    WHERE details LIKE '% – %' AND split_part(action, '.', 1) IN ('process', 'service', 'docker', 'proxmox', 'hyperv', 'localuser', 'updates');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_audit_log_agent_id",
                table: "audit_log");

            migrationBuilder.DropIndex(
                name: "ix_audit_log_customer_id",
                table: "audit_log");

            migrationBuilder.DropColumn(
                name: "audit_views_json",
                table: "users");

            migrationBuilder.DropColumn(
                name: "agent_id",
                table: "audit_log");

            migrationBuilder.DropColumn(
                name: "customer_id",
                table: "audit_log");

            migrationBuilder.DropColumn(
                name: "customer_name",
                table: "audit_log");

            migrationBuilder.DropColumn(
                name: "error",
                table: "audit_log");

            migrationBuilder.DropColumn(
                name: "job_id",
                table: "audit_log");

            migrationBuilder.DropColumn(
                name: "success",
                table: "audit_log");

            migrationBuilder.DropColumn(
                name: "target_id",
                table: "audit_log");

            migrationBuilder.DropColumn(
                name: "target_type",
                table: "audit_log");
        }
    }
}
