using System.Text.Json;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Server.ActiveDirectory;

/// <summary>Prüft Änderungen am Verzeichnis, bevor sie zum Domänencontroller gehen, und beschreibt sie fürs Protokoll. Kennwörter kommen hier nie vor.</summary>
public static class AdChanges
{
    /// <summary>So lang darf die Beschreibung im Activity Feed werden.</summary>
    private const int MaxText = 900;

    /// <summary>Das Recht, ohne das der Auftrag gar nicht erst anfängt. Was beim Anlegen, Bearbeiten und Umbenennen dazukommt, steht in <see cref="Rights"/>.</summary>
    public static string Permission(string op) => op switch
    {
        AdOps.Unlock => Permissions.AdPasswordUnlock,
        AdOps.Password or AdOps.MustChange => Permissions.AdPasswordReset,
        AdOps.Enable or AdOps.Disable => Permissions.AdManageSwitch,
        AdOps.Move => Permissions.AdManageFolders,
        AdOps.Join or AdOps.Quit => Permissions.AdManageMembers,
        AdOps.Leave => Permissions.AdManageLeave,
        AdOps.Sync => Permissions.AdManageSync,
        AdOps.Create or AdOps.Edit or AdOps.Rename => Permissions.Any.AdManage,
        AdOps.Delete => Permissions.AdDeleteObjects,
        AdOps.Restore => Permissions.AdDeleteRestore,
        AdOps.Roles => Permissions.AdAdminRoles,
        AdOps.Bin => Permissions.AdAdminBin,
        _ => Permissions.AdAdminPasswordrules,
    };

    /// <summary>Alle Rechte für einen Auftrag (ab 0.107.0). Beim Anlegen, Bearbeiten und Umbenennen kommt es darauf an, welche Art von Objekt es ist und was sich daran ändert.</summary>
    public static IReadOnlyList<string> Rights(string op, AdChangeDto d, AdTree? tree, IEnumerable<string> ids)
    {
        if (op is not (AdOps.Create or AdOps.Edit or AdOps.Rename)) return [Permission(op)];
        // Nur Mitglieder oder nur an und aus: Dafür reicht das eine Recht, wie bei den Aufträgen in der Liste.
        var bare = op == AdOps.Edit && (d with { Kind = null, Fields = d.Fields is { Count: > 0 } ? d.Fields : null, Enabled = null, Groups = null, QuitGroups = null, Members = null, QuitMembers = null, Expect = null }) == new AdChangeDto();
        // Kennt Bastion das Objekt nicht, gelten alle Arten: lieber einmal zu viel nachgesehen.
        var kinds = op == AdOps.Create ? [d.Kind] : ids.Select(i => tree?.Find(i) is >= 0 and var at ? tree[at].Kind : null).ToList();
        var needed = (bare ? [] : kinds).SelectMany(k => k switch
        {
            AdObjectKinds.User or AdObjectKinds.Contact or AdObjectKinds.Managed => [Permissions.AdManageUsers],
            AdObjectKinds.Group => [Permissions.AdManageGroups],
            AdObjectKinds.Computer => [Permissions.AdManageComputers],
            AdObjectKinds.Domain or AdObjectKinds.Unit or AdObjectKinds.Container => [Permissions.AdManageFolders],
            _ => (string[])[Permissions.AdManageUsers, Permissions.AdManageGroups, Permissions.AdManageComputers, Permissions.AdManageFolders],
        }).ToHashSet();
        if (op == AdOps.Edit && d.Enabled is not null) needed.Add(Permissions.AdManageSwitch);
        if (d.Groups is { Count: > 0 } || d.QuitGroups is { Count: > 0 } || d.Members is { Count: > 0 } || d.QuitMembers is { Count: > 0 }) needed.Add(Permissions.AdManageMembers);
        // Ein Auftrag ohne Inhalt ändert nichts, aber auch dafür braucht es ein Recht.
        return needed.Count > 0 ? [.. needed] : [Permissions.AdManageUsers];
    }

    public static AdChangeDto? Parse(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? new() : JsonSerializer.Deserialize<AdChangeDto>(json, CleanTextConverter.Web); } catch (JsonException) { return null; }
    }

    /// <summary>
    /// Admin-Konto unter den Betroffenen? Der Stand kann ein paar Stunden alt sein, deshalb prüft der Domänencontroller vor jeder Änderung selbst noch einmal.
    /// Hier geht es darum, gleich eine verständliche Antwort zu geben.
    /// </summary>
    public static string? Guarded(AdTree tree, string op, IEnumerable<string> ids, AdChangeDto d)
    {
        // Wer in eine harmlose Gruppe kommt, darf auch ein Admin sein. Bei der Gruppe selbst zählt es.
        var checks = op is AdOps.Join or AdOps.Quit ? d.Groups ?? [] : ids.Concat(d.Groups ?? []).Concat(d.QuitGroups ?? []);
        foreach (var i in checks.Select(tree.Find).Where(i => i >= 0))
            if (tree.AdminBy(i) is { } by)
                return AdObjectKinds.Folder(tree[i].Kind) ? $"In „{tree[i].Name}“ liegen Konten oder Gruppen mit Macht über die ganze Domäne. Dafür fehlt dir das Recht „{Permissions.LabelOf(Permissions.AdAdminAccounts)}“."
                    : by == tree[i].Name ? $"„{by}“ hat Macht über die ganze Domäne. Dafür fehlt dir das Recht „{Permissions.LabelOf(Permissions.AdAdminAccounts)}“."
                    : $"„{tree[i].Name}“ hat über „{by}“ Macht über die ganze Domäne. Dafür fehlt dir das Recht „{Permissions.LabelOf(Permissions.AdAdminAccounts)}“.";
        return null;
    }

    private static string Names(AdTree? tree, IEnumerable<string>? ids, int max = 10)
    {
        var all = (ids ?? []).ToList();
        var names = all.Take(max).Select(id => tree?.Find(id) is >= 0 and var i ? tree[i].Name : "unbekannt").ToList();
        return string.Join(", ", names) + (all.Count > max ? $" und {all.Count - max} weitere" : "");
    }

    public static string Describe(AdTree? tree, string op, IReadOnlyList<string> ids, AdChangeDto d, AdBaseDto? domain)
    {
        var who = Names(tree, ids);
        string Folder() => Names(tree, d.Target is { Length: > 0 } t ? [t] : []);
        var text = op switch
        {
            AdOps.Create => $"{AdObjectKinds.Title(d.Kind ?? "")} „{d.Name}“ in „{Folder()}“" + (d.Groups is { Count: > 0 } g ? $", Gruppen: {Names(tree, g)}" : ""),
            AdOps.Move => $"{who} nach „{Folder()}“",
            AdOps.Rename => $"{who} in „{d.Name}“",
            AdOps.Join => $"{who} in {Names(tree, d.Groups)}",
            AdOps.Quit => $"{who} aus {Names(tree, d.Groups)}",
            AdOps.Restore => d.Target is { Length: > 0 } ? $"{ids.Count} aus dem Papierkorb nach „{Folder()}“" : $"{ids.Count} aus dem Papierkorb",
            AdOps.Password => who + (d.MustChange == true ? " (muss bei nächster Anmeldung ändern)" : "") + (d.Unlock == true ? " (entsperrt)" : ""),
            AdOps.Leave => who + ": " + string.Join(", ", new[] { d.Enabled == false ? "deaktiviert" : null, d.Scramble ? "Kennwort ersetzt" : null, d.QuitAll ? "aus allen Gruppen entfernt" : null, d.Target is { Length: > 0 } ? $"verschoben nach „{Folder()}“" : null }.OfType<string>()),
            AdOps.Edit => $"{who}: {string.Join(", ", Changed(tree, d))}",
            AdOps.RuleSave => $"Kennwortregel „{(d.Rule is { Id.Length: > 0 } r ? r.Name : "Regel der Domäne")}“",
            AdOps.RuleDelete => $"Kennwortregel „{string.Join(", ", ids.Select(id => domain?.Rules.FirstOrDefault(x => AdTree.Key(x.Id) == AdTree.Key(id))?.Name ?? "unbekannt"))}“",
            AdOps.Roles => string.Join(", ", (d.Roles ?? []).Select(AdRoles.Title)),
            AdOps.Bin or AdOps.Sync => domain?.Domain ?? "",
            _ => who,
        };
        return text.Length > MaxText ? text[..MaxText] + " …" : text;
    }

    /// <summary>Was geändert wird, ohne die neuen Werte der Attribute: Jemand könnte dort etwas Geheimes eintippen.</summary>
    private static IEnumerable<string> Changed(AdTree? tree, AdChangeDto d)
    {
        if (d.Fields is { Count: > 0 } f) yield return string.Join(", ", f.Keys.Take(20));
        if (d.Upn is not null || d.Sam is not null) yield return "Anmeldename";
        if (d.Enabled is { } on) yield return on ? "aktiviert" : "deaktiviert";
        if (d.Unlock == true) yield return "entsperrt";
        if (d.MustChange is { } must) yield return must ? "muss Kennwort ändern" : "muss Kennwort nicht ändern";
        if (d.NeverExpires is { } never) yield return never ? "Kennwort läuft nie ab" : "Kennwort läuft ab";
        if (d.Expires is { } day) yield return day.Length > 0 ? $"Konto läuft ab am {day}" : "Konto läuft nie ab";
        if (d.Hours is not null) yield return "Anmeldezeiten";
        if (d.Computers is not null) yield return "erlaubte Computer";
        if (d.Groups is { Count: > 0 } g) yield return $"neu in {Names(tree, g)}";
        if (d.QuitGroups is { Count: > 0 } q) yield return $"nicht mehr in {Names(tree, q)}";
        if (d.Members is { Count: > 0 } m) yield return $"neue Mitglieder: {Names(tree, m)}";
        if (d.QuitMembers is { Count: > 0 } x) yield return $"entfernte Mitglieder: {Names(tree, x)}";
        if (d.Primary is { } p) yield return $"Hauptgruppe {Names(tree, [p])}";
        if (d.Scope is not null || d.Distribution is not null) yield return "Art der Gruppe";
        if (d.Protected is { } guard) yield return guard ? "gegen Löschen geschützt" : "Löschschutz aufgehoben";
        if (d.Boss is { } boss) yield return boss.Length > 0 ? $"Vorgesetzter oder Verwalter: {Names(tree, [boss])}" : "ohne Vorgesetzten oder Verwalter";
    }
}
