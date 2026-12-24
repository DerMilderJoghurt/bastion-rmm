using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Bastion.Server.Vulnerabilities;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Search;

/// <summary>
/// Globale Suche (Strg+K, ab 0.25.0): Kunden, Standorte, Geräte, Benutzer und Gruppen, seit 0.70.0 auch Ansprechpartner, CVE-Nummern,
/// einzelne Einstellungen und Rechte, seit 0.70.4 auch Zuweisungen, dazu Geräte, Kunden und Standorte über Tags, eigene Felder, Notizen und Gerätekategorien.
/// Liefert nur, was der angemeldete Benutzer sehen darf.
/// </summary>
public static class SearchEndpoint
{
    public const int PerKind = 8;

    /// <param name="Links">Knöpfe unter dem gewählten Treffer.</param>
    public sealed record Hit(string Kind, string Title, string? Sub, string Href, bool? Online = null, IReadOnlyList<Badge>? Badges = null, IReadOnlyList<Link>? Links = null, DeviceIcon? Look = null);
    /// <param name="Tone">on, off, critical, high, medium, low oder leer.</param>
    public sealed record Badge(string Text, string Tone = "");
    /// <param name="Kind">phone oder mail.</param>
    public sealed record Link(string Kind, string Text, string Href);

    public static IEndpointRouteBuilder MapSearch(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/search", async (string? q, UserAccess users, BastionDbContext db, AgentConnectionTracker tracker, SettingsIndex settings, AssignmentReview review, CancellationToken ct) =>
        {
            var text = (q ?? "").Trim();
            if (text.Length is < 1 or > 100) return Results.Json(Array.Empty<Hit>());
            var access = await users.GetAsync(ct);
            // Jedes Wort muss passen, egal an welcher Stelle und in welcher Reihenfolge (ab 0.70.4).
            var words = await SearchWords.LoadAsync(db, text, access.HasGlobal(Permissions.AssignmentsView) ? review : null, ct);
            var likes = words.Select(w => w.Like).ToArray();
            var hits = new List<Hit>();

            if (CveId.Range(text) is { } range && access.HasAny(Permissions.VulnerabilitiesView)) await VulnerabilitiesAsync(hits, range, db, access, tracker, ct);
            if (access.HasAny(Permissions.CustomersView)) await ContactsAsync(hits, text, words, db, access, ct);
            var (devices, named) = access.HasAny(Permissions.DevicesView) ? await DevicesAsync(words, likes, db, access, tracker, ct) : ([], false);
            var customers = access.HasAny(Permissions.CustomersView) ? await CustomersAsync(words, likes, db, access, ct) : [];
            // Meint die Eingabe eher den Kunden als eines seiner Geräte, steht er zuerst da.
            var customerFirst = !named && customers.Any(c => c.Kind == "customer" && words.All(w => SearchWords.Has(c.Title, w.Text)));
            hits.AddRange(customerFirst ? customers.Concat(devices) : devices.Concat(customers));
            if (access.HasGlobal(Permissions.AssignmentsView))
            {
                var rules = db.AssignmentRules.AsNoTracking().Where(r => r.PilotOf == null);
                foreach (var w in words) rules = rules.Where(r => EF.Functions.ILike(r.Name, w.Like, "\\") || r.Tags.Any(t => EF.Functions.ILike(t, w.Like, "\\")));
                hits.AddRange((await rules.OrderBy(r => r.Name).Take(PerKind).Select(r => new { r.Id, r.Name, r.Tags, r.Active }).ToListAsync(ct))
                    .Select(r => new Hit("assignment", r.Name, string.Join(" · ", r.Tags.Prepend("Zuweisung")), $"/assignments/{r.Id}", Badges: r.Active ? null : [new("AUS", "off")])));
            }
            hits.AddRange(settings.All.Where(s => s.Matches(text) && access.HasGlobal(s.Permission)).OrderByDescending(s => SettingEntry.Matches(s.Title, text)).Take(PerKind)
                .Select(s => new Hit("setting", s.Title, $"Einstellungen › {s.Page}", s.Href, Badges: s.State is { } state ? [new(state, state switch { "AN" => "on", "AUS" => "off", _ => "" })] : null)));
            if (access.HasGlobal(Permissions.UsersView))
            {
                hits.AddRange(Permissions.All.Where(p => text.Length > 1 && SettingEntry.Matches(p.Label, text)).Take(PerKind)
                    .Select(p => new Hit("permission", p.Label, $"Einstellungen › Rollen & Rechte › {p.Area}", "/settings/roles")));
                var people = db.Users.AsNoTracking();
                foreach (var w in words) people = people.Where(u => EF.Functions.ILike(u.Username, w.Like, "\\") || EF.Functions.ILike(u.DisplayName, w.Like, "\\") || EF.Functions.ILike(u.Email, w.Like, "\\"));
                hits.AddRange((await people.OrderBy(u => u.Username).Take(PerKind).Select(u => new { u.Id, u.Username, u.DisplayName, u.Disabled }).ToListAsync(ct))
                    .Select(u => new Hit("user", string.IsNullOrEmpty(u.DisplayName) ? u.Username : u.DisplayName, u.Username + (u.Disabled ? " · deaktiviert" : ""), $"/users/{u.Id}")));
                var roles = await db.Roles.AsNoTracking().Where(g => likes.All(l => EF.Functions.ILike(g.Name, l, "\\")))
                    .OrderBy(g => g.Name).Take(PerKind).Select(g => new { g.Id, g.Name }).ToListAsync(ct);
                hits.AddRange(roles.Select(g => new Hit("role", g.Name, "Rolle", $"/settings/roles/{g.Id}")));
            }
            return Results.Json(hits);
        });
        return app;
    }

    /// <summary>Geräte und Netzwerkgeräte. Named: Mindestens eines heißt so wie eines der Wörter, sonst passt nur Kunde, Notiz und so weiter.</summary>
    private static async Task<(List<Hit> Hits, bool Named)> DevicesAsync(List<SearchWord> words, string[] likes, BastionDbContext db, EffectiveAccess access, AgentConnectionTracker tracker, CancellationToken ct)
    {
        var agents = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView);
        var network = NetworkDeviceService.Filter(db.NetworkDevices.AsNoTracking(), access);
        foreach (var w in words)
        {
            var wide = SearchWords.IsWide(w.Text);
            agents = agents.Where(a => EF.Functions.ILike(a.Hostname, w.Like, "\\")
                || (a.SystemHostname != null && EF.Functions.ILike(a.SystemHostname, w.Like, "\\"))
                || (a.LastUser != null && EF.Functions.ILike(a.LastUser, w.Like, "\\"))
                || (a.SerialNumber != null && EF.Functions.ILike(a.SerialNumber, w.Like, "\\"))
                || (a.PublicIp != null && EF.Functions.ILike(a.PublicIp, w.Like, "\\"))
                || (a.LastRemoteIp != null && EF.Functions.ILike(a.LastRemoteIp, w.Like, "\\"))
                || (a.Site != null && (EF.Functions.ILike(a.Site.Name, w.Like, "\\") || EF.Functions.ILike(a.Site.Customer!.Name, w.Like, "\\")))
                || wide && (EF.Functions.ILike(a.Notes, w.Like, "\\") || a.Tags.Any(t => EF.Functions.ILike(t, w.Like, "\\")))
                || w.Ids.Contains(a.Id)
                || (w.Server && (a.DeviceTypeOverride ?? a.DeviceType) == "Server")
                || (w.Notebook && (a.DeviceTypeOverride ?? a.DeviceType) != "Server" && a.IsLaptop == true)
                || (w.Workstation && (a.DeviceTypeOverride ?? a.DeviceType) != "Server" && a.IsLaptop != true));
            network = network.Where(d => EF.Functions.ILike(d.Name, w.Like, "\\") || EF.Functions.ILike(d.Host, w.Like, "\\") || (d.Ip != null && EF.Functions.ILike(d.Ip, w.Like, "\\")) || (d.Mac != null && EF.Functions.ILike(d.Mac, w.Like, "\\"))
                || EF.Functions.ILike(d.Customer!.Name, w.Like, "\\") || (d.Site != null && EF.Functions.ILike(d.Site.Name, w.Like, "\\"))
                || wide && (EF.Functions.ILike(d.Notes, w.Like, "\\") || d.Tags.Any(t => EF.Functions.ILike(t, w.Like, "\\")))
                || w.Ids.Contains(d.Id) || w.KindList.Contains(d.Kind));
        }
        // Zuerst, wessen Name passt, dann alles, was über Kunde, Notiz, Tag und so weiter dazukommt.
        var found = await agents.OrderByDescending(a => likes.All(l => EF.Functions.ILike(a.Hostname, l, "\\"))).ThenByDescending(a => likes.Any(l => EF.Functions.ILike(a.Hostname, l, "\\"))).ThenBy(a => a.Hostname).Take(PerKind)
            .Select(a => new { a.Id, a.Hostname, a.SystemHostname, a.OsDescription, a.DeviceType, a.DeviceTypeOverride, a.IsLaptop, a.LastUser, a.SerialNumber, a.Notes, a.Tags, Customer = a.Site != null ? a.Site.Customer!.Name : null, Site = a.Site != null ? a.Site.Name : null })
            .ToListAsync(ct);
        var hits = found.Select(d =>
        {
            var kind = NetworkDeviceKinds.ForAgent(d.DeviceTypeOverride ?? d.DeviceType, d.IsLaptop);
            string?[] seen = [d.SystemHostname, d.Customer ?? "Nicht zugeordnet", d.Site, d.OsDescription];
            return new Hit("device", d.Hostname, Sub(seen.Concat(Why(words, d.Id, [d.Hostname, .. seen], d.Tags, d.Notes, kind.Label, ("Benutzer", string.IsNullOrEmpty(d.LastUser) ? null : DeviceSessions.Full(d.LastUser, d.SystemHostname ?? d.Hostname)), ("Seriennummer", d.SerialNumber)))),
                $"/devices/{d.Id}", tracker.IsConnected(d.Id), Look: kind.View);
        }).ToList();
        var others = await network.OrderByDescending(d => likes.All(l => EF.Functions.ILike(d.Name, l, "\\"))).ThenByDescending(d => likes.Any(l => EF.Functions.ILike(d.Name, l, "\\"))).ThenBy(d => d.Name).Take(PerKind)
            .Select(d => new { Device = d, Customer = d.Customer!.Name, Site = d.Site != null ? d.Site.Name : null }).ToListAsync(ct);
        hits.AddRange(others.Select(d =>
        {
            var kind = NetworkDeviceKinds.Find(d.Device.Kind);
            string?[] seen = [d.Customer, d.Site, kind.Label, d.Device.Host];
            return new Hit("device", d.Device.Name, Sub(seen.Concat(Why(words, d.Device.Id, [d.Device.Name, .. seen], d.Device.Tags, d.Device.Notes, null, ("MAC", d.Device.Mac)))),
                $"/network-devices/{d.Device.Id}", d.Device.Online == true && d.Device.MonitorId is { } m && tracker.IsConnected(m), Look: kind.View);
        }));
        return (hits, hits.Any(h => words.Any(w => SearchWords.Has(h.Title, w.Text))));
    }

    private static async Task<List<Hit>> CustomersAsync(List<SearchWord> words, string[] likes, BastionDbContext db, EffectiveAccess access, CancellationToken ct)
    {
        var customers = UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.CustomersView);
        var allowed = access.CustomerIds(Permissions.CustomersView)?.ToList();
        var sites = db.Sites.AsNoTracking().Where(s => allowed == null || allowed.Contains(s.CustomerId));
        foreach (var w in words)
        {
            var wide = SearchWords.IsWide(w.Text);
            customers = customers.Where(c => EF.Functions.ILike(c.Name, w.Like, "\\") || w.Ids.Contains(c.Id)
                || wide && (EF.Functions.ILike(c.Number, w.Like, "\\") || EF.Functions.ILike(c.Matchcode, w.Like, "\\") || EF.Functions.ILike(c.City, w.Like, "\\") || EF.Functions.ILike(c.Notes, w.Like, "\\") || c.Tags.Any(t => EF.Functions.ILike(t, w.Like, "\\"))));
            sites = sites.Where(s => EF.Functions.ILike(s.Name, w.Like, "\\") || EF.Functions.ILike(s.Customer!.Name, w.Like, "\\") || w.Ids.Contains(s.Id)
                || wide && (EF.Functions.ILike(s.Address, w.Like, "\\") || EF.Functions.ILike(s.Notes, w.Like, "\\") || s.Tags.Any(t => EF.Functions.ILike(t, w.Like, "\\"))));
        }
        // Passt nur der Name des Kunden, steht der schon da, seine Standorte sind dann keine eigenen Treffer.
        sites = sites.Where(s => !likes.All(l => EF.Functions.ILike(s.Customer!.Name, l, "\\")) || likes.Any(l => EF.Functions.ILike(s.Name, l, "\\")));
        var found = await customers.OrderByDescending(c => likes.All(l => EF.Functions.ILike(c.Name, l, "\\"))).ThenBy(c => c.Name).Take(PerKind).Select(c => new { c.Id, c.Name, c.Number, c.Matchcode, c.City, c.Notes, c.Tags }).ToListAsync(ct);
        var hits = found.Select(c => new Hit("customer", c.Name, Sub(new[] { "Kunde" }.Concat(Why(words, c.Id, [c.Name], c.Tags, c.Notes, null, ("Nummer", c.Number), ("Kurzname", c.Matchcode), ("Ort", c.City)))), $"/customers/{c.Id}")).ToList();
        hits.AddRange((await sites.OrderByDescending(s => likes.Any(l => EF.Functions.ILike(s.Name, l, "\\"))).ThenBy(s => s.Name).Take(PerKind).Select(s => new { s.Id, s.Name, s.Address, s.Notes, s.Tags, Customer = s.Customer!.Name }).ToListAsync(ct))
            .Select(s => new Hit("site", s.Name, Sub(new[] { "Standort", s.Customer }.Concat(Why(words, s.Id, [s.Name, s.Customer], s.Tags, s.Notes, null, ("Anschrift", s.Address)))), $"/sites/{s.Id}")));
        return hits;
    }

    private static string Sub(IEnumerable<string?> parts) => string.Join(" · ", parts.Where(s => !string.IsNullOrEmpty(s)));

    /// <summary>Warum ein Treffer dabei ist, für die Wörter, die man ihm sonst nicht ansieht: „Tag: Kasse“, „Notiz: … steht im Keller …“.</summary>
    internal static IEnumerable<string> Why(IReadOnlyList<SearchWord> words, Guid id, IReadOnlyList<string?> seen, IEnumerable<string> tags, string? notes, string? kind, params (string Label, string? Text)[] more)
        => words.Where(w => !seen.Any(s => SearchWords.Has(s, w.Text))).Select(w =>
            tags.FirstOrDefault(t => SearchWords.Has(t, w.Text)) is { } tag ? $"Tag: {tag}"
            : w.Places.GetValueOrDefault(id) is { } place ? place
            : more.FirstOrDefault(m => SearchWords.Has(m.Text, w.Text)) is { Label: not null } hit ? $"{hit.Label}: {SearchWords.Snippet(hit.Text!, w.Text)}"
            : kind is not null && SearchWords.Has(kind, w.Text) ? kind
            : SearchWords.Has(notes, w.Text) ? $"Notiz: {SearchWords.Snippet(notes!, w.Text)}" : null).OfType<string>().Distinct();

    private static async Task ContactsAsync(List<Hit> hits, string text, List<SearchWord> words, BastionDbContext db, EffectiveAccess access, CancellationToken ct)
    {
        var allowed = access.CustomerIds(Permissions.CustomersView)?.ToList();
        var contacts = db.CustomerContacts.AsNoTracking().Where(c => allowed == null || allowed.Contains(c.CustomerId));
        var digits = Digits(text);
        // Nummern stehen mit Leerzeichen, Klammern oder +49 da, gesucht wird nach den Ziffern.
        List<Guid> byNumber = digits.Length >= 4 && text.All(c => char.IsAsciiDigit(c) || " +-/()".Contains(c))
            ? (await contacts.Where(c => c.Phone != "" || c.Mobile != "").Select(c => new { c.Id, c.Phone, c.Mobile }).ToListAsync(ct))
                .Where(c => Digits(c.Phone).Contains(digits) || Digits(c.Mobile).Contains(digits)).Select(c => c.Id).Take(PerKind).ToList() : [];
        var number = byNumber.Count > 0;
        var query = contacts.Where(c => number && byNumber.Contains(c.Id));
        if (!number)
        {
            query = contacts;
            foreach (var w in words)
                query = query.Where(c => EF.Functions.ILike(c.Name, w.Like, "\\") || EF.Functions.ILike(c.Position, w.Like, "\\") || EF.Functions.ILike(c.Email, w.Like, "\\") || EF.Functions.ILike(c.Phone, w.Like, "\\") || EF.Functions.ILike(c.Mobile, w.Like, "\\")
                    || db.Customers.Any(x => x.Id == c.CustomerId && EF.Functions.ILike(x.Name, w.Like, "\\")));
            // Der Name des Kunden allein meint nicht jeden Ansprechpartner dort.
            var likes = words.Select(w => w.Like).ToArray();
            query = query.Where(c => !db.Customers.Any(x => x.Id == c.CustomerId && likes.All(l => EF.Functions.ILike(x.Name, l, "\\"))) || likes.Any(l => EF.Functions.ILike(c.Name, l, "\\")));
        }
        var found = await query
            .OrderBy(c => c.Name).Take(PerKind)
            .Select(c => new { c.Name, c.Position, c.Email, c.Phone, c.Mobile, c.CustomerId, Customer = db.Customers.Where(x => x.Id == c.CustomerId).Select(x => x.Name).FirstOrDefault(), Site = db.Sites.Where(s => s.Id == c.SiteId).Select(s => s.Name).FirstOrDefault() })
            .ToListAsync(ct);
        hits.AddRange(found.Select(c => new Hit("contact", c.Name, string.Join(" · ", new[] { c.Position, c.Customer, c.Site }.Where(s => !string.IsNullOrEmpty(s))), $"/customers/{c.CustomerId}?tab=contacts",
            Links: [.. new[] { c.Phone, c.Mobile }.Where(n => Digits(n).Length > 2).Distinct().Select(n => new Link("phone", n, "tel:" + (n.TrimStart().StartsWith('+') ? "+" : "") + Digits(n.Replace("(0)", "", StringComparison.Ordinal)))),
                .. c.Email.Contains('@') ? [new Link("mail", "E-Mail", "mailto:" + Uri.EscapeDataString(c.Email).Replace("%40", "@", StringComparison.Ordinal))] : Array.Empty<Link>()])));
    }

    private static string Digits(string text) => string.Concat(text.Where(char.IsAsciiDigit));

    private static async Task VulnerabilitiesAsync(List<Hit> hits, IReadOnlyList<(long From, long To)> range, BastionDbContext db, EffectiveAccess access, AgentConnectionTracker tracker, CancellationToken ct)
    {
        // Höchstens vier Bereiche: 4- bis 7-stellige Nummern.
        var (a, b, c, d) = (At(0), At(1), At(2), At(3));
        (long From, long To) At(int i) => i < range.Count ? range[i] : (0, 0);
        var devices = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.VulnerabilitiesView)
            .Select(x => new { x.Id, x.Hostname, Customer = x.Site != null ? x.Site.Customer!.Name : null }).ToDictionaryAsync(x => x.Id, ct);
        var exact = range.Count > 0 && range[0].To - range[0].From == 1 ? range[0].From : 0;
        var known = await db.VulnCves.AsNoTracking()
            .Where(x => x.Id >= a.From && x.Id < a.To || x.Id >= b.From && x.Id < b.To || x.Id >= c.From && x.Id < c.To || x.Id >= d.From && x.Id < d.To)
            .Where(x => x.Id == exact || db.VulnFindings.Any(f => f.Cve == x.Id))
            .OrderByDescending(x => x.Id == exact).ThenByDescending(x => x.Severity).ThenByDescending(x => x.Score).ThenBy(x => x.Id).Take(PerKind)
            .Select(x => new { x.Id, x.Severity, x.Score, Exploited = db.VulnExploited.Any(e => e.Cve == x.Id) }).ToListAsync(ct);
        foreach (var cve in known)
        {
            var affected = await VulnView.AffectedAsync(db, devices.Keys, cve.Id, ct);
            var count = affected.Select(x => x.Agent).Distinct().Count();
            if (count == 0 && cve.Id != exact) continue;
            var (word, tone) = cve.Severity switch { 4 => ("KRITISCH", "critical"), 3 => ("HOCH", "high"), 2 => ("MITTEL", "medium"), 1 => ("NIEDRIG", "low"), _ => ("OHNE BEWERTUNG", "") };
            List<Badge> badges = [new(cve.Score is { } score ? $"{word} {score.ToString("0.0", System.Globalization.CultureInfo.GetCultureInfo("de-DE"))}" : word, tone)];
            if (cve.Exploited) badges.Add(new("AUSGENUTZT", "critical"));
            var programs = affected.Select(x => x.Program).Distinct().ToList();
            var versions = affected.Select(x => x.Fixed).Distinct().ToList();
            var sub = count == 0 ? "Kein Gerät betroffen" : string.Join(" · ", new[] {
                programs[0] + (programs.Count > 1 ? $" und {programs.Count - 1} weitere" : ""),
                versions.Count > 1 ? null : versions[0] is { } version ? $"behoben ab {version}" : "noch keine Korrektur",
                count == 1 ? "1 Gerät betroffen" : $"{count} Geräte betroffen" }.Where(s => s is not null));
            var text = CveId.Text(cve.Id);
            hits.Add(new("vulnerability", text, sub, $"/security?q={text}&unfixed=true", Badges: badges));
            if (cve.Id != exact || count == 0) continue;
            hits.AddRange(affected.GroupBy(x => x.Agent).Select(g => (Device: devices[g.Key], Programs: g.Select(p => p.Version.Length > 0 && !p.Program.Contains(p.Version, StringComparison.Ordinal) ? $"{p.Program} {p.Version}" : p.Program).Distinct().ToList()))
                .OrderBy(x => x.Device.Hostname, StringComparer.OrdinalIgnoreCase).Take(PerKind)
                .Select(x => new Hit("affected", x.Device.Hostname, string.Join(" · ", new[] { x.Device.Customer ?? "Nicht zugeordnet" }.Concat(x.Programs.Take(2))), $"/devices/{x.Device.Id}?tab=vulnerabilities&q={text}&unfixed=true", tracker.IsConnected(x.Device.Id))));
            hits.Add(new("action", count == 1 ? "Unter „Sicherheit“ öffnen" : $"Alle {count} unter „Sicherheit“ öffnen", "Liste mit Filter auf diese CVE", $"/security?q={text}&unfixed=true#geraete"));
        }
    }

    internal static string EscapeLike(string text) => text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
