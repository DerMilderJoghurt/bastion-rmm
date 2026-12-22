using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class Roles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_permission_grants_groups_group_id",
                table: "permission_grants");

            migrationBuilder.DropCheckConstraint(
                name: "ck_permission_grants_principal",
                table: "permission_grants");

            // Aus Gruppen werden Rollen: die Zeilen bleiben, damit ihre Rechte und Verweise erhalten bleiben.
            migrationBuilder.RenameTable(name: "groups", newName: "roles");
            migrationBuilder.Sql("ALTER TABLE roles RENAME CONSTRAINT pk_groups TO pk_roles;");
            migrationBuilder.RenameIndex(name: "ix_groups_name", table: "roles", newName: "ix_roles_name");

            migrationBuilder.RenameColumn(
                name: "group_id",
                table: "permission_grants",
                newName: "role_id");

            migrationBuilder.RenameIndex(
                name: "ix_permission_grants_group_id",
                table: "permission_grants",
                newName: "ix_permission_grants_role_id");

            migrationBuilder.AddColumn<bool>(
                name: "is_system",
                table: "roles",
                type: "boolean",
                nullable: false,
                defaultValue: false);
            migrationBuilder.Sql("ALTER TABLE roles ALTER COLUMN is_system DROP DEFAULT;");

            migrationBuilder.AddColumn<Guid>(
                name: "role_id",
                table: "users",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "user_views_json",
                table: "users",
                type: "text",
                nullable: true);

            migrationBuilder.Sql(AssignRoles);

            migrationBuilder.DropTable(
                name: "user_groups");

            migrationBuilder.CreateIndex(
                name: "ix_users_role_id",
                table: "users",
                column: "role_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_permission_grants_principal",
                table: "permission_grants",
                sql: "(user_id IS NULL) <> (role_id IS NULL)");

            migrationBuilder.AddForeignKey(
                name: "fk_permission_grants_roles_role_id",
                table: "permission_grants",
                column: "role_id",
                principalTable: "roles",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_users_roles_role_id",
                table: "users",
                column: "role_id",
                principalTable: "roles",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <summary>
        /// Gibt jedem Benutzer genau eine Rolle, ohne dass jemand Rechte gewinnt oder verliert: Vollzugriff wird zur
        /// Systemrolle Administrator, wer in mehreren Gruppen war, bekommt eine Rolle mit der Summe ihrer Rechte.
        /// Rechte direkt am Benutzer bleiben als zusätzliche Rechte bestehen.
        /// </summary>
        private const string AssignRoles = """
            DO $$
            DECLARE
                admin uuid;
                combo record;
                combined uuid;
                base text;
                label text;
                n int;
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM users) AND NOT EXISTS (SELECT 1 FROM roles) THEN RETURN; END IF;

                SELECT r.id INTO admin FROM roles r
                WHERE EXISTS (SELECT 1 FROM permission_grants g WHERE g.role_id = r.id AND g.permission = '*' AND g.customer_id IS NULL)
                ORDER BY (r.name = 'Administratoren') DESC, (SELECT count(*) FROM user_groups ug WHERE ug.group_id = r.id) DESC, r.created_utc, r.id
                LIMIT 1;
                IF admin IS NULL THEN
                    admin := gen_random_uuid();
                    label := 'Administrator'; n := 1;
                    WHILE EXISTS (SELECT 1 FROM roles WHERE name = label) LOOP
                        label := 'Administrator (System' || CASE WHEN n > 1 THEN ' ' || n ELSE '' END || ')'; n := n + 1;
                    END LOOP;
                    INSERT INTO roles (id, name, description, is_system, created_utc) VALUES (admin, label, '', true, now());
                    INSERT INTO permission_grants (id, role_id, permission) VALUES (gen_random_uuid(), admin, '*');
                END IF;
                UPDATE roles SET is_system = true, description = 'Voller Zugriff, nicht änderbar.' WHERE id = admin;
                UPDATE roles SET name = 'Administrator'
                WHERE id = admin AND name = 'Administratoren' AND NOT EXISTS (SELECT 1 FROM roles WHERE name = 'Administrator');
                DELETE FROM permission_grants WHERE role_id = admin AND NOT (permission = '*' AND customer_id IS NULL);

                -- Vollzugriff direkt am Benutzer.
                UPDATE users SET role_id = admin
                WHERE EXISTS (SELECT 1 FROM permission_grants g WHERE g.user_id = users.id AND g.permission = '*' AND g.customer_id IS NULL);
                DELETE FROM permission_grants WHERE user_id IS NOT NULL AND permission = '*' AND customer_id IS NULL;

                -- Vollzugriff über eine Gruppe: weitere Gruppen ändern daran nichts.
                UPDATE users SET role_id = (
                    SELECT ug.group_id FROM user_groups ug
                    JOIN permission_grants g ON g.role_id = ug.group_id AND g.permission = '*' AND g.customer_id IS NULL
                    WHERE ug.user_id = users.id ORDER BY (ug.group_id = admin) DESC, ug.group_id LIMIT 1)
                WHERE role_id IS NULL;

                -- Genau eine Gruppe.
                UPDATE users SET role_id = (SELECT ug.group_id FROM user_groups ug WHERE ug.user_id = users.id)
                WHERE role_id IS NULL AND (SELECT count(*) FROM user_groups ug WHERE ug.user_id = users.id) = 1;

                -- Mehrere Gruppen: eine gemeinsame Rolle je Kombination.
                FOR combo IN
                    SELECT m.ids, min(m.names) AS names, array_agg(m.user_id) AS members FROM (
                        SELECT ug.user_id, array_agg(ug.group_id ORDER BY ug.group_id) AS ids, string_agg(r.name, ' + ' ORDER BY r.name) AS names
                        FROM user_groups ug JOIN roles r ON r.id = ug.group_id JOIN users u ON u.id = ug.user_id
                        WHERE u.role_id IS NULL GROUP BY ug.user_id) m
                    GROUP BY m.ids
                LOOP
                    base := CASE WHEN length(combo.names) > 90 THEN left(combo.names, 89) || '…' ELSE combo.names END;
                    label := base; n := 2;
                    WHILE EXISTS (SELECT 1 FROM roles WHERE name = label) LOOP label := base || ' (' || n || ')'; n := n + 1; END LOOP;
                    combined := gen_random_uuid();
                    INSERT INTO roles (id, name, description, is_system, created_utc)
                    VALUES (combined, label, left('Beim Umstieg auf Rollen zusammengeführt aus den Gruppen ' || combo.names, 1000), false, now());
                    INSERT INTO permission_grants (id, role_id, permission, customer_id)
                    SELECT gen_random_uuid(), combined, d.permission, d.customer_id
                    FROM (SELECT DISTINCT permission, customer_id FROM permission_grants WHERE role_id = ANY (combo.ids)) d;
                    UPDATE users SET role_id = combined WHERE id = ANY (combo.members);
                END LOOP;

                UPDATE audit_log SET target_type = 'role' WHERE target_type = 'group';
            END $$;
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_permission_grants_roles_role_id",
                table: "permission_grants");

            migrationBuilder.DropForeignKey(
                name: "fk_users_roles_role_id",
                table: "users");

            migrationBuilder.DropIndex(
                name: "ix_users_role_id",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "ck_permission_grants_principal",
                table: "permission_grants");

            migrationBuilder.DropColumn(
                name: "is_system",
                table: "roles");
            migrationBuilder.RenameIndex(name: "ix_roles_name", table: "roles", newName: "ix_groups_name");
            migrationBuilder.Sql("ALTER TABLE roles RENAME CONSTRAINT pk_roles TO pk_groups;");
            migrationBuilder.RenameTable(name: "roles", newName: "groups");

            migrationBuilder.DropColumn(
                name: "user_views_json",
                table: "users");

            migrationBuilder.RenameColumn(
                name: "role_id",
                table: "permission_grants",
                newName: "group_id");

            migrationBuilder.RenameIndex(
                name: "ix_permission_grants_role_id",
                table: "permission_grants",
                newName: "ix_permission_grants_group_id");

            migrationBuilder.CreateTable(
                name: "user_groups",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    group_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_groups", x => new { x.user_id, x.group_id });
                    table.ForeignKey(
                        name: "fk_user_groups_groups_group_id",
                        column: x => x.group_id,
                        principalTable: "groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_user_groups_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.Sql("INSERT INTO user_groups (user_id, group_id) SELECT id, role_id FROM users WHERE role_id IS NOT NULL; " +
                "UPDATE audit_log SET target_type = 'group' WHERE target_type = 'role';");
            migrationBuilder.DropColumn(
                name: "role_id",
                table: "users");

            migrationBuilder.AddCheckConstraint(
                name: "ck_permission_grants_principal",
                table: "permission_grants",
                sql: "(user_id IS NULL) <> (group_id IS NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_user_groups_group_id",
                table: "user_groups",
                column: "group_id");

            migrationBuilder.AddForeignKey(
                name: "fk_permission_grants_groups_group_id",
                table: "permission_grants",
                column: "group_id",
                principalTable: "groups",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
