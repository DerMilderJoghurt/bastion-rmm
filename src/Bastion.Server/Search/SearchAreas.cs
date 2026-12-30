using System.Globalization;
using System.Text;
using Bastion.Server.Infrastructure;
using Bastion.Server.Users;

namespace Bastion.Server.Search;

/// <summary>Ein Bereich der globalen Suche (ab 0.76.1). Kommt einer dazu, braucht er hier eine Zeile und in <see cref="SearchEndpoint"/> seine Treffer.</summary>
/// <param name="Stage">Welle, in der seine Treffer kommen: 1 = sofort, 2 und 3 = teurere Bereiche. Jede Welle ist ein eigener Aufruf, langsame halten schnelle nie auf.</param>
/// <param name="MinLength">So viele Zeichen braucht die normale Suche, bevor der Bereich mitsucht.</param>
/// <param name="Normal">false = nur über „/“ sinnvoll.</param>
/// <param name="Hint">Steht da, solange nach der Wahl über „/“ noch nichts eingegeben ist und der Bereich ohne Eingabe nichts zeigt.</param>
public sealed record SearchArea(string Key, string Label, string Icon, int Stage, Func<EffectiveAccess, bool> May, int MinLength = 1, bool Normal = true, string? Hint = null)
{
    /// <summary>Was hinter dem Schrägstrich steht, in der Sprache des Benutzers: „Check-Pakete“ → check-pakete.</summary>
    public string Slug => SlugOf(Texts.Say(Label));

    internal static string SlugOf(string label)
    {
        var text = new StringBuilder();
        foreach (var c in label.ToLower(CultureInfo.CurrentCulture))
            if (char.IsLetterOrDigit(c)) text.Append(c);
            else if (text.Length > 0 && text[^1] != '-') text.Append('-');
        return text.ToString().Trim('-');
    }
}

public static class SearchAreas
{
    public const string Device = "device", Customer = "customer", Site = "site", Contact = "contact", Favorite = "favorite", Assignment = "assignment", Package = "package", Alarm = "alarm", Check = "check",
        Vm = "vm", Software = "software", Service = "service", Failure = "failure", Vulnerability = "vulnerability", Inventory = "inventory", Setting = "setting", Page = "page", User = "user", Role = "role",
        Permission = "permission", Tag = "tag", Field = "field", Token = "token", Feed = "feed", Talk = "talk";
    private const string Type = "Tippe mindestens zwei Zeichen.";

    /// <summary>In dieser Reihenfolge stehen sie im Menü nach „/“ und im Profil.</summary>
    public static readonly IReadOnlyList<SearchArea> All =
    [
        new(Device, "Geräte", "M3 4h18v12H3zM8 20h8M12 16v4", 1, a => a.HasAny(Permissions.DevicesView)),
        new(Customer, "Kunden", "M4 20V8l6-4 6 4v12M16 11h4v9M4 20h16", 1, a => a.HasAny(Permissions.CustomersView)),
        new(Site, "Standorte", "M12 21s-7-6.2-7-12a7 7 0 0 1 14 0c0 5.8-7 12-7 12zM12 11a2 2 0 1 0 0-4 2 2 0 0 0 0 4z", 1, a => a.HasAny(Permissions.CustomersViewSites)),
        new(Contact, "Ansprechpartner", "M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM4 21a8 8 0 0 1 16 0", 1, a => a.HasAny(Permissions.CustomersViewContacts)),
        // In der normalen Suche stehen Favoriten bei gleich guten Treffern ohnehin oben.
        new(Favorite, "Favoriten", Favorites.FavoriteStars.Icon, 1, a => a.HasAny(Permissions.DevicesView) || a.HasAny(Permissions.CustomersView), Normal: false),
        new(Alarm, "Alarme", "M12 3l9 16H3zM12 10v4M12 17h.01", 2, a => a.HasAny(Permissions.ChecksViewAlarms), 2),
        new(Check, "Checks", "M4 6l1.5 1.5L8 5M4 12l1.5 1.5L8 11M4 18l1.5 1.5L8 17M12 6h8M12 12h8M12 18h8", 2, a => a.HasAny(Permissions.ChecksView), 2),
        new(Package, "Check-Pakete", "M12 3l8 4.5v9L12 21l-8-4.5v-9zM12 12l8-4.5M12 12v9M12 12L4 7.5", 1, a => a.HasGlobal(Permissions.ChecksViewPackages)),
        new(Assignment, "Zuweisungen", "M4 6h10M4 12h16M4 18h7M17 4l3 2-3 2", 1, a => a.HasGlobal(Permissions.AssignmentsView)),
        new(Talk, "KI-Chats", "M4 5h16v11H9l-5 4zM8 9h8M8 12.5h5", 2, a => a.HasAny(Permissions.AiChat), 3, Hint: Type),
        new(Vm, "VMs und Container", "M3 3h18v7H3zM3 14h18v7H3zM7 6.5h.01M7 17.5h.01", 2, a => a.HasAny(Permissions.HyperVView) || a.HasAny(Permissions.ProxmoxView) || a.HasAny(Permissions.DockerView), 2),
        new(Software, "Software", "M12 3l8 4.5v9L12 21l-8-4.5v-9zM12 12l8-4.5M12 12v9M12 12L4 7.5", 2, a => InfraSection.Find("software")!.Allowed(a), 3, Hint: Type),
        new(Service, "Dienste", "M4 5h16v5H4zM4 14h16v5H4zM8 7.5h.01M8 16.5h.01", 2, a => InfraSection.Find("services")!.Allowed(a), 3, Hint: Type),
        new(Failure, "Installationsfehler", "M12 3v7M9 7l3 3 3-3M4 12v8h16v-8M10 13.5l4 4M14 13.5l-4 4", 2, a => a.HasAny(Permissions.SoftwareViewErrors), 2),
        new(Vulnerability, "Schwachstellen", "M12 3l8 4v5c0 5-3.5 8-8 9-4.5-1-8-4-8-9V7z", 1, a => a.HasAny(Permissions.VulnerabilitiesView)),
        new(Inventory, "Inventar", "M4 5h16v5H4zM4 14h16v5H4zM8 7.5h.01M8 16.5h.01", 3, a => InfraSection.All.Any(s => s.Allowed(a)), 3, Hint: Type),
        new(Tag, "Tags", "M3 12V4h8l10 10-8 8zM7.5 8.5h.01", 1, a => a.HasAny(Permissions.DevicesView)),
        new(Field, "Eigene Felder", "M4 6h16M4 12h16M4 18h10", 1, a => a.HasAny(Permissions.DevicesView) || a.HasAny(Permissions.CustomersView), 2),
        new(Setting, "Einstellungen", "M4 6h10M18 6h2M4 12h4M12 12h8M4 18h12M20 18h0M14 4v4M8 10v4M16 16v4", 1, _ => true),
        new(Page, "Seiten", "M5 3h10l4 4v14H5zM15 3v4h4", 1, _ => true),
        new(User, "Benutzer", "M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM4 21a8 8 0 0 1 16 0", 1, a => a.HasGlobal(Permissions.UsersView)),
        new(Role, "Rollen", "M9 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM2 21a7 7 0 0 1 14 0M16 4a4 4 0 0 1 0 8M22 21a7 7 0 0 0-4-6.3", 1, a => a.HasGlobal(Permissions.UsersViewRoles)),
        new(Permission, "Rechte", "M12 3l8 4v5c0 5-3.5 8-8 9-4.5-1-8-4-8-9V7z", 1, a => a.HasGlobal(Permissions.UsersViewRoles), 2),
        new(Token, "Installations-Tokens", "M21 2l-2 2M15.5 7.5l3 3L22 7l-3-3M11.4 11.6a5 5 0 1 1-7 7 5 5 0 0 1 7-7zM11.4 11.6L15.5 7.5", 1, a => a.HasAny(Permissions.TokensView), 2),
        new(Feed, "Activity Feed", "M3 12h4l3-8 4 16 3-8h4", 2, a => a.HasGlobal(Permissions.AuditView), 3),
    ];

    public static SearchArea? Find(string? key) => All.FirstOrDefault(a => a.Key == key);

    /// <summary>Nur bekannte Bereiche, die nicht angekreuzt sind. Gespeichert wird, was fehlt: Neue Bereiche sind dann von selbst dabei.</summary>
    public static string[] Off(IEnumerable<SearchArea> offered, IEnumerable<string> on, EffectiveAccess access, IEnumerable<string> before)
    {
        var chosen = on.ToHashSet();
        // Bereiche, die der Benutzer gerade nicht sehen darf, behalten ihre Einstellung.
        return [.. offered.Where(a => a.May(access) ? !chosen.Contains(a.Key) : before.Contains(a.Key)).Select(a => a.Key)];
    }
}
