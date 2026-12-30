using Bastion.Server.Checks;
using Bastion.Server.CustomFields;
using Bastion.Server.Favorites;
using Bastion.Server.Infrastructure;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Pages.Devices;
using Bastion.Server.Users;
using Bastion.Server.Virtual;
using Microsoft.EntityFrameworkCore;
using static Bastion.Server.Search.SearchEndpoint;

namespace Bastion.Server.Search;

/// <summary>Die Bereiche, die seit 0.76.1 dazugehören: Checks und Alarme, VMs, Software, Dienste und das übrige Inventar, Installationsfehler, Tags, eigene Felder, Tokens und Activity Feed.</summary>
internal static class SearchMore
{
    /// <summary>So weit zurück reicht die Suche im Activity Feed, sonst müsste sie jedes Mal die ganze Tabelle lesen. Alles findet die Seite selbst.</summary>
    public const int FeedRows = 20_000;

    private static bool All(IReadOnlyList<SearchWord> words, params string?[] texts) => words.All(w => texts.Any(t => SearchWords.Has(t, w.Text)));
    private static bool Any(IReadOnlyList<SearchWord> words, params string?[] texts) => words.Any(w => texts.Any(t => SearchWords.Has(t, w.Text)));

    public static async Task<List<Hit>> ChecksAsync(Request s, bool alarms, bool checks, CancellationToken ct)
    {
        var rows = await s.Services.GetRequiredService<AlarmBoard>().RowsAsync(s.Db, UserAccess.FilterDevices(s.Db.Agents, s.Access, Permissions.ChecksViewAlarms), NetworkDeviceService.Filter(s.Db.NetworkDevices, s.Access, Permissions.ChecksViewAlarms), _ => false, ct);
        var found = rows.Where(r => All(s.Words, r.Name, r.SensorTitle, r.Device, r.Customer, r.Site, r.Bad ? r.Message : null))
            .OrderBy(r => r.Severity switch { "bad" => 0, "warn" => 1, _ => 2 }).ThenBy(r => r.Situation == "open" ? 0 : 1).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Device, StringComparer.OrdinalIgnoreCase).ToList();
        var hits = new List<Hit>();
        if (alarms) hits.AddRange(found.Where(r => r.Bad).Take(s.Take).Select(r => Row("alarm", r)));
        // Ein Gerätename allein meint nicht jeden Check darauf. Was schon als Alarm dasteht, steht nicht zweimal da.
        if (checks) hits.AddRange(found.Where(r => !r.Contact && (!alarms || !r.Bad) && (s.Single || Any(s.Words, r.Name, r.SensorTitle))).Take(s.Take).Select(r => Row("check", r)));
        return hits;

        static Hit Row(string kind, AlarmRow r) => new(kind, r.Name, Sub([r.Device, r.Customer, r.Bad ? r.Message : null]),
            r.Contact ? $"{(r.Net ? "/network-devices/" : "/devices/")}{r.Agent}" : r.Net ? $"/network-devices/{r.Agent}?check={r.Id}" : $"/devices/{r.Agent}?tab=checks&check={r.Id}",
            Badges: r.Severity switch { "bad" => [new("KRITISCH", "critical")], "warn" => [new("WARNUNG", "high")], "ok" => [new("OK", "on")], _ => null });
    }

    public static async Task<List<Hit>> PackagesAsync(Request s, CancellationToken ct)
    {
        var (packages, stars) = (s.Db.CheckPackages.AsNoTracking(), s.Stars(FavoriteKinds.Package));
        if (s.OnlyStarred) packages = packages.Where(p => stars.Contains(p.Id));
        foreach (var w in s.Words) packages = packages.Where(p => EF.Functions.ILike(p.Name, w.Like, "\\") || EF.Functions.ILike(p.Description, w.Like, "\\"));
        return (await packages.OrderByDescending(p => s.Likes.All(l => EF.Functions.ILike(p.Name, l, "\\"))).ThenByDescending(p => stars.Contains(p.Id)).ThenBy(p => p.Name).Take(s.Take).Select(p => new { p.Id, p.Name, p.Description, p.Enabled }).ToListAsync(ct))
            .Select(p => new Hit("package", p.Name, Sub(["Check-Paket", p.Description]), $"/check-packages/{p.Id}", Badges: p.Enabled ? null : [new("AUS", "off")], Star: stars.Contains(p.Id))).ToList();
    }

    public static async Task<List<Hit>> GuestsAsync(Request s, CancellationToken ct)
    {
        var hits = (await s.Services.GetRequiredService<VmLinks>().GuestsAsync(s.Access, ct))
            .SelectMany(c => VmGuests.Group(c.Guests).Select(g => (g.Best, c.Customer))).Where(g => All(s.Words, g.Best.Name, g.Best.Host, g.Customer, g.Best.Id))
            // Der Host allein meint nicht jede VM darauf.
            .Where(g => s.Single || Any(s.Words, g.Best.Name, g.Best.Id))
            .OrderBy(g => g.Best.Name, StringComparer.CurrentCultureIgnoreCase).Take(s.Take)
            .Select(g => new Hit("vm", g.Best.Name, Sub([$"{(g.Best.Id.StartsWith("lxc/", StringComparison.Ordinal) ? "Container" : "VM")} auf {g.Best.Host}", g.Customer]), DetailsModel.VmHref(g.Best), g.Best.Running)).ToList();
        if (s.Text.Length < InfraSearch.MinLength || !s.Access.HasAny(Permissions.DockerView)) return hits;
        var docker = await s.Services.GetRequiredService<InfraSearch>().FindAsync(s.Access, s.Text, s.Take, ct, k => k == "containers");
        hits.AddRange(docker.Groups.SelectMany(g => g.Hits).Take(s.Take).Select(h => new Hit("vm", h.Title, Sub([$"Docker auf {docker.Devices[h.Id].Name}", docker.Devices[h.Id].Customer]), $"/devices/{h.Id}?tab=docker")));
        return hits;
    }

    /// <summary>Software und Dienste: je Name eine Zeile mit der Zahl der Geräte, die Liste dahinter öffnet das Inventar.</summary>
    public static async Task<List<Hit>> GroupedAsync(Request s, string kind, string section, CancellationToken ct)
    {
        const int Read = 2000;
        var found = await s.Services.GetRequiredService<InfraSearch>().FindAsync(s.Access, s.Text, Read, ct, k => k == section);
        return found.Groups.SelectMany(g => g.Hits).GroupBy(h => h.Title, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Title: g.Key, Devices: g.Select(h => h.Id).Distinct().ToList()))
            .OrderByDescending(g => s.Words.Count > 0 && g.Title.StartsWith(s.Words[0].Text, StringComparison.CurrentCultureIgnoreCase)).ThenByDescending(g => g.Devices.Count).ThenBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).Take(s.Take)
            .Select(g => new Hit(kind, g.Title, g.Devices.Count == 1 ? Sub([found.Devices[g.Devices[0]].Name, found.Devices[g.Devices[0]].Customer]) : $"auf {g.Devices.Count} Geräten", $"/infrastructure/{section}?q={Uri.EscapeDataString(g.Title)}")).ToList();
    }

    /// <summary>Das übrige Inventar. In der normalen Suche nur, in welchen Bereichen etwas passt, sonst die Einträge selbst.</summary>
    public static async Task<List<Hit>> InventoryAsync(Request s, CancellationToken ct)
    {
        var found = await s.Services.GetRequiredService<InfraSearch>().FindAsync(s.Access, s.Text, s.Single ? PerKind : 1, ct, k => k is not ("software" or "services" or "containers"));
        if (s.Single)
            return found.Groups.SelectMany(g => g.Hits.Select(h => new Hit("inventory", h.Title, Sub([g.Title, found.Devices[h.Id].Name, h.Where]), $"/infrastructure/{g.Key}?q={Uri.EscapeDataString(s.Text)}"))).Take(s.Take * 2).ToList();
        return found.Groups.Take(s.Take).Select(g => new Hit("inventory", g.Title, g.Total == 1 ? Sub([g.Hits[0].Title, found.Devices[g.Hits[0].Id].Name]) : $"{g.Total} Treffer", $"/infrastructure/search?q={Uri.EscapeDataString(s.Text)}")).ToList();
    }

    public static async Task<List<Hit>> FailuresAsync(Request s, CancellationToken ct)
    {
        var devices = UserAccess.FilterDevices(s.Db.Agents.AsNoTracking(), s.Access, Permissions.SoftwareViewErrors).Where(a => a.RemovalRequestedUtc == null);
        var query = s.Db.InstallFailures.AsNoTracking().Where(f => f.FixedUtc == null).Join(devices, f => f.AgentId, a => a.Id, (f, a) => new { f.AgentId, f.Title, f.Version, f.Cause, f.AtUtc, a.Hostname, Customer = a.Site != null ? a.Site.Customer!.Name : null });
        foreach (var w in s.Words) query = query.Where(f => EF.Functions.ILike(f.Title, w.Like, "\\") || EF.Functions.ILike(f.Hostname, w.Like, "\\") || f.Customer != null && EF.Functions.ILike(f.Customer, w.Like, "\\"));
        return (await query.OrderByDescending(f => f.AtUtc).Take(s.Take).ToListAsync(ct))
            .Select(f => new Hit("failure", f.Title, Sub([f.Hostname, f.Customer, (Shared.Contracts.InstallCauses.All.GetValueOrDefault(f.Cause) ?? Shared.Contracts.InstallCauses.All[Shared.Contracts.InstallCauses.Unknown]).Text]), $"/install-errors?device={f.AgentId}")).ToList();
    }

    public static async Task<List<Hit>> TagsAsync(Request s, CancellationToken ct)
        => (await s.Db.Tags.AsNoTracking().Where(t => s.Likes.All(l => EF.Functions.ILike(t.Name, l, "\\"))).OrderBy(t => t.Name).Take(s.Take).Select(t => t.Name).ToListAsync(ct))
            .Select(t => new Hit("tag", t, "Geräte mit diesem Tag", $"/devices?tag={Uri.EscapeDataString(t)}")).ToList();

    /// <summary>Felder nach Namen. Ihre Werte stehen in der normalen Suche schon beim Gerät („Raum: 12“), einzeln erscheinen sie nur im gewählten Bereich.</summary>
    public static async Task<List<Hit>> FieldsAsync(Request s, CancellationToken ct)
    {
        var fields = await s.Db.CustomFields.AsNoTracking().Where(f => f.Type != "password").OrderBy(f => f.Name).ToListAsync(ct);
        var hits = s.Access.HasGlobal(Permissions.CustomFieldsManageView)
            ? fields.Where(f => All(s.Words, f.Name, f.TechName)).Take(s.Take).Select(f => new Hit("field", f.Name, Sub(["Eigenes Feld", f.Description]), $"/settings/fields#find={Uri.EscapeDataString("Felder")}")).ToList() : [];
        if (!s.Single || s.Words.Count == 0) return hits;
        var byId = fields.ToDictionary(f => f.Id);
        var known = byId.Keys.ToList();
        var users = fields.Any(f => f.Type == "user") ? await CustomFieldService.UsersAsync(s.Db, ct) : new Dictionary<Guid, string>();
        var names = new Dictionary<Guid, (string Name, string Href)>();
        if (s.Access.HasAny(Permissions.DevicesViewFields))
        {
            foreach (var a in await UserAccess.FilterDevices(s.Db.Agents.AsNoTracking(), s.Access, Permissions.DevicesView).Select(a => new { a.Id, a.Hostname }).ToListAsync(ct)) names[a.Id] = (a.Hostname, $"/devices/{a.Id}?tab=custom");
            foreach (var d in await NetworkDeviceService.Filter(s.Db.NetworkDevices.AsNoTracking(), s.Access).Select(d => new { d.Id, d.Name }).ToListAsync(ct)) names[d.Id] = (d.Name, $"/network-devices/{d.Id}");
        }
        if (s.Access.HasAny(Permissions.CustomersView))
        {
            var customers = UserAccess.FilterCustomers(s.Db.Customers.AsNoTracking(), s.Access, Permissions.CustomersView);
            foreach (var c in await customers.Select(c => new { c.Id, c.Name }).ToListAsync(ct)) names[c.Id] = (c.Name, $"/customers/{c.Id}?tab=custom");
            foreach (var x in await s.Db.Sites.AsNoTracking().Where(x => customers.Any(c => c.Id == x.CustomerId)).Select(x => new { x.Id, x.Name }).ToListAsync(ct)) names[x.Id] = (x.Name, $"/sites/{x.Id}");
        }
        var targets = names.Keys.ToList();
        hits.AddRange((await s.Db.CustomFieldValues.AsNoTracking().Where(v => v.Value != "" && known.Contains(v.FieldId) && targets.Contains(v.TargetId)).Select(v => new { v.FieldId, v.TargetId, v.Value }).ToListAsync(ct))
            .Select(v => (Field: byId[v.FieldId], names[v.TargetId].Name, names[v.TargetId].Href, Text: CustomFieldRules.Display(byId[v.FieldId], v.Value, users)))
            .Where(v => All(s.Words, v.Text, v.Field.Name, v.Name)).OrderBy(v => v.Field.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase).Take(s.Take)
            .Select(v => new Hit("field", v.Text, $"{v.Field.Name} · {v.Name}", v.Href)));
        return hits;
    }

    /// <summary>Nur Bezeichnung und Ziel, der Token selbst ist nirgends gespeichert.</summary>
    public static async Task<List<Hit>> TokensAsync(Request s, CancellationToken ct)
    {
        var allowed = s.Access.CustomerIds(Permissions.TokensView)?.ToList();
        var now = DateTimeOffset.UtcNow;
        var tokens = s.Db.InstallTokens.AsNoTracking().Where(t => t.RevokedUtc == null && (allowed == null || allowed.Contains(t.Site!.CustomerId)));
        foreach (var w in s.Words) tokens = tokens.Where(t => EF.Functions.ILike(t.Note, w.Like, "\\") || EF.Functions.ILike(t.Site!.Name, w.Like, "\\") || EF.Functions.ILike(t.Site!.Customer!.Name, w.Like, "\\"));
        // In der normalen Suche bringt ein Kundenname sonst jeden seiner Tokens.
        if (!s.Single) tokens = tokens.Where(t => s.Likes.Any(l => EF.Functions.ILike(t.Note, l, "\\")));
        return (await tokens.OrderBy(t => t.ExpiresUtc < now).ThenByDescending(t => t.CreatedUtc).Take(s.Take).Select(t => new { t.Note, t.ExpiresUtc, Site = t.Site!.Name, Customer = t.Site.Customer!.Name }).ToListAsync(ct))
            .Select(t => new Hit("token", t.Note.Length > 0 ? t.Note : "Ohne Bezeichnung", Sub([t.Customer, t.Site]), "/install-tokens", Badges: t.ExpiresUtc < now ? [new("ABGELAUFEN", "off")] : null)).ToList();
    }

    /// <summary>Unterhaltungen mit der KI: die eigenen und die öffentlichen, nie fremde private und nichts aus dem Papierkorb.</summary>
    public static async Task<List<Hit>> TalksAsync(Request s, CancellationToken ct)
    {
        if (s.Words.Count == 0 || s.Services.GetRequiredService<UserAccess>().UserId is not { } me || !s.Services.GetRequiredService<Ai.AiStore>().Ready) return [];
        var found = await Ai.AiEndpoints.Find(s.Db, s.Db.AiChats.AsNoTracking().Where(c => c.DeletedUtc == null && (c.UserId == me || c.Public)), s.Likes)
            .OrderByDescending(c => c.ActiveUtc).Take(s.Single ? s.Take : 4).Select(c => new { c.Id, c.Title, c.UserId, c.Public, Owner = s.Db.Users.Where(u => u.Id == c.UserId).Select(u => u.DisplayName != "" ? u.DisplayName : u.Username).FirstOrDefault() }).ToListAsync(ct);
        var places = await Ai.AiEndpoints.PlacesAsync(s.Db, [.. found.Select(c => c.Id)], s.Words, ct);
        return [.. found.Select(c => new Hit("talk", c.Title, places.TryGetValue(c.Id, out var p) ? p.Text : c.UserId == me ? null : c.Owner, $"/assistant#{c.Id}" + (p.Message > 0 ? $":{p.Message}" : ""), Badges: c.Public ? [new("Öffentlich", "info")] : null))];
    }

    public static async Task<List<Hit>> FeedAsync(Request s, CancellationToken ct)
    {
        var entries = s.Db.AuditLog.AsNoTracking().OrderByDescending(a => a.Id).Take(FeedRows);
        foreach (var w in s.Words)
        {
            var named = AuditActions.Matching(w.Text);
            entries = entries.Where(a => named.Contains(a.Action) || EF.Functions.ILike(a.UserName, w.Like, "\\") || EF.Functions.ILike(a.Target, w.Like, "\\") || EF.Functions.ILike(a.CustomerName, w.Like, "\\") || EF.Functions.ILike(a.Details, w.Like, "\\"));
        }
        var found = await entries.OrderByDescending(a => a.Id).Take(s.Single ? s.Take : 4).Select(a => new { a.Action, a.Target, a.Details, a.UserName, a.TimeUtc }).ToListAsync(ct);
        if (found.Count == 0) return [];
        var hits = found.Select(a => new Hit("feed", AuditActions.Describe(a.Action), Sub([a.TimeUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm"), a.UserName, a.Target, a.Details]), Link(a.Target))).ToList();
        if (s.Text.Length > 0) hits.Add(new("feed", "Alle Treffer im Activity Feed", null, Link("")));
        return hits;

        string Link(string target) => $"/audit?q={Uri.EscapeDataString(s.Text.Length > 0 ? s.Text : target)}";
    }
}
