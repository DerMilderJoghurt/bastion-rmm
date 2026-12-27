using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private const string TagUsers = "Benutzer", TagRoles = "Rollen und Rechte", TagKeys = "API-Keys", TagAudit = "Activity Feed";
    private const string PermHint = "Ersetzt alle Rechte in diesem Bereich. Welche es gibt, zeigt list_permissions.", ScopeText = "Id eines Kunden: Rechte nur dort. Ohne Angabe gelten sie für alle Kunden.";

    private static Operation OnUser(string method, string path, string id, string summary, string handler) => Page(method, "/users/{id}" + path, id, TagUsers, summary, "/Users/Details", handler).Needs(P.UsersManage);
    private static Operation Own(string method, string path, string id, string tag, string summary, Delegate run) => new(method, path, id, tag, summary, new QueryTarget(run));

    private static IEnumerable<Operation> ForUsers() =>
    [
        Query("/me", "whoami", TagKeys, "Mit welchem Namen und welchen Rechten dieser Schlüssel arbeitet", ApiQueries.MeAsync),
        Own("GET", "/api-keys", "list_api_keys", TagKeys, "Alle API-Keys, ohne den Schlüssel selbst", ApiQueries.KeysAsync).Needs(P.ApiManage),
        Own("POST", "/api-keys", "create_api_key", TagKeys, "API-Key anlegen", ApiQueries.CreateKeyAsync).Needs(P.ApiManage).Require("name", "role").Hint("Der Schlüssel steht nur einmal in dieser Antwort. Die Rolle darf nicht mehr dürfen als der Aufrufer selbst. " + KeyHint),
        Own("PUT", "/api-keys/{id}", "update_api_key", TagKeys, "API-Key ändern, auch pausieren oder deaktivieren", ApiQueries.UpdateKeyAsync).Needs(P.ApiManage).Hint(KeyHint),
        Own("POST", "/api-keys/{id}/revoke", "revoke_api_key", TagKeys, "API-Key widerrufen, er gilt danach nie wieder", ApiQueries.RevokeKeyAsync).Needs(P.ApiManage).Risky(),
        Own("DELETE", "/api-keys/{id}", "delete_api_key", TagKeys, "Widerrufenen oder abgelaufenen API-Key aus der Liste entfernen", ApiQueries.DeleteKeyAsync).Needs(P.ApiManage).Risky(),
        Own("GET", "/ai-programs", "list_ai_programs", TagKeys, "KI-Programme, die über die Bastion-Anmeldung verbunden sind", ApiQueries.ProgramsAsync).Needs(P.ApiManage),
        Own("PUT", "/ai-programs/{id}/name", "rename_ai_program", TagKeys, "Verbundenes KI-Programm umbenennen", ApiQueries.RenameProgramAsync).Needs(P.ApiManage).Require("name"),
        Own("DELETE", "/ai-programs/{id}", "disconnect_ai_program", TagKeys, "KI-Programm trennen, es verliert sofort den Zugriff", ApiQueries.DisconnectProgramAsync).Needs(P.ApiManage).Risky(),

        Page("GET", "/users", "list_users", TagUsers, "Alle Benutzer mit Rolle, Zustand und letzter Anmeldung", "/Users/Index", "Rows").Needs(P.UsersView),
        Page("GET", "/users/{id}", "get_user", TagUsers, "Ein Benutzer mit seinen eigenen Rechten", "/Users/Details").Needs(P.UsersView).About("scope", ScopeText).Show<Pages.Users.DetailsModel>(m => new
        {
            id = m.User2.Id, username = m.User2.Username, displayName = m.User2.DisplayName, email = m.User2.Email, disabled = m.User2.Disabled, locked = m.Locked, mustChangePassword = m.User2.MustChangePassword, twoFactor = m.User2.TotpEnabled, twoFactorRule = m.TwoFactorRule,
            created = m.User2.CreatedUtc, lastLogin = m.User2.LastLoginUtc, sessions = m.SessionCount, permissions = m.Editor.Granted, scopes = m.Editor.Scopes,
        }),
        Page("POST", "/users", "create_user", TagUsers, "Benutzer anlegen", "/Users/Index", "Create").Needs(P.UsersManage).Require("username", "password").Optional("mustChange").OneOf("twoFactorRule", "global", "required", "exempt"),
        OnUser("PUT", "", "update_user", "Benutzer ändern, auch deaktivieren", "Save").Bound().Merge().OneOf("twoFactorRule", "global", "required", "exempt"),
        OnUser("PUT", "/password", "set_user_password", "Kennwort eines Benutzers setzen", "Password").Require("password").Risky(),
        OnUser("PUT", "/role", "set_user_role", "Rolle eines Benutzers ändern, ohne Angabe keine", "Role"),
        OnUser("PUT", "/permissions", "set_user_permissions", "Eigene Rechte eines Benutzers zusätzlich zur Rolle setzen", "Permissions").Require("perms").Hint(PermHint).About("scope", ScopeText).Risky(),
        OnUser("POST", "/reset-two-factor", "reset_two_factor", "Zweiten Faktor eines Benutzers zurücksetzen", "ResetTwoFactor").Risky(),
        OnUser("POST", "/end-sessions", "end_user_sessions", "Benutzer überall abmelden", "EndSessions").Risky(),
        OnUser("POST", "/unlock", "unlock_user", "Gesperrten Benutzer entsperren", "Unlock"),
        OnUser("DELETE", "", "delete_user", "Benutzer löschen", "Delete").Risky(),
        Page("GET", "/users/logins", "list_logins", TagUsers, "Anmeldungen und fehlgeschlagene Versuche", "/Users/Logins").Needs(P.UsersView).About("user", "Nur die Anmeldungen dieses Benutzers.").Show<Pages.Users.LoginsModel>(m => m.Rows),
        Page("POST", "/users/logins/seen", "acknowledge_logins", TagUsers, "Fehlgeschlagene Anmeldungen als gesehen markieren", "/Users/Logins", "Seen").Needs(P.UsersView).Bound("none"),
        Page("DELETE", "/users/logins/{id}", "delete_login", TagUsers, "Eintrag aus den Anmeldungen löschen", "/Users/Logins", "Delete").Needs(P.UsersView).Bound("none").Risky(),
        Page("POST", "/users/logins/block", "block_login_address", TagUsers, "Adresse aus den Anmeldungen sperren", "/Users/Logins", "Block").Needs(P.SettingsManage).Bound("none").Require("address").About("minutes", "Dauer in Minuten, 0 = bis man sie wieder freigibt."),

        Query("/permissions", "list_permissions", TagRoles, "Alle Rechte von Bastion mit Beschreibung", ApiQueries.PermissionList),
        Page("GET", "/roles", "list_roles", TagRoles, "Alle Rollen mit ihren Rechten", "/Settings/Roles").Needs(P.UsersView).Show<Pages.Settings.RolesModel>(m => m.Roles),
        Page("GET", "/roles/{id}", "get_role", TagRoles, "Eine Rolle mit ihren Rechten", "/Settings/Role").Needs(P.UsersView).About("scope", ScopeText).Show<Pages.Settings.RoleModel>(m => new { id = m.Role.Id, name = m.Role.Name, description = m.Role.Description, permissions = m.Editor.Granted, scopes = m.Editor.Scopes }),
        Page("POST", "/roles", "create_role", TagRoles, "Rolle anlegen, auf Wunsch als Kopie", "/Settings/Roles", "Create").Needs(P.UsersManage).Require("name"),
        Page("PUT", "/roles/{id}", "update_role", TagRoles, "Rolle umbenennen", "/Settings/Role", "Save").Needs(P.UsersManage).Merge(),
        Page("PUT", "/roles/{id}/permissions", "set_role_permissions", TagRoles, "Rechte einer Rolle setzen", "/Settings/Role", "Permissions").Needs(P.UsersManage).Require("perms").Hint(PermHint).About("scope", ScopeText).Risky(),
        Page("PUT", "/roles/permissions", "set_role_matrix", TagRoles, "Rechte mehrerer Rollen auf einmal setzen", "/Settings/Roles", "Matrix").Needs(P.UsersManage).Hint("Ein Objekt mit der Id der Rolle als Name und der Liste ihrer Rechte als Wert.").Risky(),
        Page("DELETE", "/roles/{id}", "delete_role", TagRoles, "Rolle löschen", "/Settings/Roles", "Delete").Needs(P.UsersManage).Risky(),

        Page("GET", "/activity", "list_activity", TagAudit, "Activity Feed: Wer hat wann was getan", "/Audit/Index").Needs(P.AuditView).Hide("ctag", "dtag", "area").Optional("p", "per").About("from", "Ab diesem Tag, zum Beispiel 2026-12-01.").About("to", "Bis zu diesem Tag.").About("q", "Suche in Benutzer, Ziel und Einzelheiten.").About("class", "Art des Geräts.").About("action", "Kurzname der Aktion, zum Beispiel device.create.").Show<Pages.Audit.IndexModel>(m => new
        {
            total = m.Total, page = m.PageNo, pages = m.Pages,
            entries = m.Entries.Select(e => new { id = e.Id, time = e.TimeUtc, user = e.UserName, ip = e.Ip, action = e.Action, target = e.Target, type = e.TargetType, targetId = e.TargetId, device = e.AgentId, customer = e.CustomerName, details = e.Details, success = e.Success, error = e.Error, finished = e.FinishedUtc, changes = Json(e.ChangesJson) }),
        }),
        Page("GET", "/activity/export", "export_activity", TagAudit, "Activity Feed als CSV", "/Audit/Index", "Export").Needs(P.AuditView).Hide("ctag", "dtag", "area", "p", "per").File(),
        Page("GET", "/work-times", "list_work_times", TagAudit, "Zeiten der Fernwartungen und Terminals", "/Audit/Times").Needs(P.AuditView).Hide("ctag", "dtag", "fcustomer", "fdevice", "fuser", "ftype", "start", "end", "length").Optional("p", "per").Show<Pages.Audit.TimesModel>(m => new { total = m.Total, page = m.PageNo, pages = m.Pages, sum = m.Sum, rows = m.Rows }),
        Page("GET", "/work-times/export", "export_work_times", TagAudit, "Zeiten der Fernwartungen als CSV", "/Audit/Times", "Export").Needs(P.AuditView).Hide("ctag", "dtag", "fcustomer", "fdevice", "fuser", "ftype", "start", "end", "length", "p", "per").File(),
    ];

    private const string KeyHint = "„expires“ ist der letzte gültige Tag. „ips“ sind erlaubte Adressen oder Netze, mit Komma getrennt. In „windows“ stehen Zeitfenster aus „days“ (1 = Montag bis 7 = Sonntag), „from“ und „to“.";
}
