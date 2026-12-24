using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Bastion.Server.Vulnerabilities;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Search;

/// <summary>
/// Globale Suche (Strg+K, ab 0.25.0): Kunden, Standorte, Geräte, Benutzer und Gruppen, seit 0.70.0 auch Ansprechpartner, CVE-Nummern,
/// einzelne Einstellungen und Rechte.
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
        app.MapGet("/api/search", async (string? q, UserAccess users, BastionDbContext db, AgentConnectionTracker tracker, SettingsIndex settings, CancellationToken ct) =>
        {
            var text = (q ?? "").Trim();
            if (text.Length is < 1 or > 100) return Results.Json(Array.Empty<Hit>());
            var access = await users.GetAsync(ct);
            var like = "%" + EscapeLike(text) + "%";
            var hits = new List<Hit>();

            if (CveId.Range(text) is { } range && access.HasAny(Permissions.VulnerabilitiesView)) await VulnerabilitiesAsync(hits, range, db, access, tracker, ct);
            if (access.HasAny(Permissions.CustomersView)) await ContactsAsync(hits, text, like, db, access, ct);
            if (access.HasAny(Permissions.DevicesView))
            {
                var devices = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView)
                    .Where(a => EF.Functions.ILike(a.Hostname, like, "\\")
                                || (a.SystemHostname != null && EF.Functions.ILike(a.SystemHostname, like, "\\"))
                                || (a.LastUser != null && EF.Functions.ILike(a.LastUser, like, "\\"))
                                || (a.SerialNumber != null && EF.Functions.ILike(a.SerialNumber, like, "\\"))
                                || (a.PublicIp != null && EF.Functions.ILike(a.PublicIp, like, "\\"))
                                || (a.LastRemoteIp != null && EF.Functions.ILike(a.LastRemoteIp, like, "\\")))
                    .OrderBy(a => a.Hostname).Take(PerKind)
                    .Select(a => new { a.Id, a.Hostname, a.SystemHostname, a.OsDescription, a.DeviceType, a.DeviceTypeOverride, a.IsLaptop, Customer = a.Site != null ? a.Site.Customer!.Name : null, Site = a.Site != null ? a.Site.Name : null })
                    .ToListAsync(ct);
                hits.AddRange(devices.Select(d => new Hit("device", d.Hostname,
                    string.Join(" · ", new[] { d.SystemHostname, d.Customer ?? "Nicht zugeordnet", d.Site, d.OsDescription }.Where(s => !string.IsNullOrEmpty(s))),
                    $"/devices/{d.Id}", tracker.IsConnected(d.Id), Look: NetworkDeviceKinds.ForAgent(d.DeviceTypeOverride ?? d.DeviceType, d.IsLaptop).View)));
                var network = await NetworkDeviceService.Filter(db.NetworkDevices.AsNoTracking(), access)
                    .Where(d => EF.Functions.ILike(d.Name, like, "\\") || EF.Functions.ILike(d.Host, like, "\\") || (d.Ip != null && EF.Functions.ILike(d.Ip, like, "\\")) || (d.Mac != null && EF.Functions.ILike(d.Mac, like, "\\")))
                    .OrderBy(d => d.Name).Take(PerKind).Select(d => new { Device = d, Customer = d.Customer!.Name, Site = d.Site != null ? d.Site.Name : null }).ToListAsync(ct);
                hits.AddRange(network.Select(d => new Hit("device", d.Device.Name,
                    string.Join(" · ", new[] { d.Customer, d.Site, NetworkDeviceKinds.Find(d.Device.Kind).Label, d.Device.Host }.Where(s => !string.IsNullOrEmpty(s))),
                    $"/network-devices/{d.Device.Id}", d.Device.Online == true && d.Device.MonitorId is { } m && tracker.IsConnected(m), Look: NetworkDeviceKinds.Find(d.Device.Kind).View)));
            }
            if (access.HasAny(Permissions.CustomersView))
            {
                var customers = await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.CustomersView)
                    .Where(c => EF.Functions.ILike(c.Name, like, "\\"))
                    .OrderBy(c => c.Name).Take(PerKind).Select(c => new { c.Id, c.Name }).ToListAsync(ct);
                hits.AddRange(customers.Select(c => new Hit("customer", c.Name, "Kunde", $"/customers/{c.Id}")));

                var allowed = access.CustomerIds(Permissions.CustomersView)?.ToList();
                var sites = await db.Sites.AsNoTracking()
                    .Where(s => allowed == null || allowed.Contains(s.CustomerId))
                    .Where(s => EF.Functions.ILike(s.Name, like, "\\"))
                    .OrderBy(s => s.Name).Take(PerKind).Select(s => new { s.Id, s.Name, Customer = s.Customer!.Name }).ToListAsync(ct);
                hits.AddRange(sites.Select(s => new Hit("site", s.Name, $"Standort · {s.Customer}", $"/sites/{s.Id}")));
            }
            hits.AddRange(settings.All.Where(s => s.Matches(text) && access.HasGlobal(s.Permission)).OrderByDescending(s => SettingEntry.Matches(s.Title, text)).Take(PerKind)
                .Select(s => new Hit("setting", s.Title, $"Einstellungen › {s.Page}", s.Href, Badges: s.State is { } state ? [new(state, state switch { "AN" => "on", "AUS" => "off", _ => "" })] : null)));
            if (access.HasGlobal(Permissions.UsersView))
            {
                hits.AddRange(Permissions.All.Where(p => text.Length > 1 && SettingEntry.Matches(p.Label, text)).Take(PerKind)
                    .Select(p => new Hit("permission", p.Label, $"Einstellungen › Rollen & Rechte › {p.Area}", "/settings/roles")));
                var people = await db.Users.AsNoTracking()
                    .Where(u => EF.Functions.ILike(u.Username, like, "\\") || EF.Functions.ILike(u.DisplayName, like, "\\") || EF.Functions.ILike(u.Email, like, "\\"))
                    .OrderBy(u => u.Username).Take(PerKind).Select(u => new { u.Id, u.Username, u.DisplayName, u.Disabled }).ToListAsync(ct);
                hits.AddRange(people.Select(u => new Hit("user", string.IsNullOrEmpty(u.DisplayName) ? u.Username : u.DisplayName,
                    u.Username + (u.Disabled ? " · deaktiviert" : ""), $"/users/{u.Id}")));
                var roles = await db.Roles.AsNoTracking().Where(g => EF.Functions.ILike(g.Name, like, "\\"))
                    .OrderBy(g => g.Name).Take(PerKind).Select(g => new { g.Id, g.Name }).ToListAsync(ct);
                hits.AddRange(roles.Select(g => new Hit("role", g.Name, "Rolle", $"/settings/roles/{g.Id}")));
            }
            return Results.Json(hits);
        });
        return app;
    }

    private static async Task ContactsAsync(List<Hit> hits, string text, string like, BastionDbContext db, EffectiveAccess access, CancellationToken ct)
    {
        var allowed = access.CustomerIds(Permissions.CustomersView)?.ToList();
        var contacts = db.CustomerContacts.AsNoTracking().Where(c => allowed == null || allowed.Contains(c.CustomerId));
        var digits = Digits(text);
        // Nummern stehen mit Leerzeichen, Klammern oder +49 da, gesucht wird nach den Ziffern.
        List<Guid> byNumber = digits.Length >= 4 && text.All(c => char.IsAsciiDigit(c) || " +-/()".Contains(c))
            ? (await contacts.Where(c => c.Phone != "" || c.Mobile != "").Select(c => new { c.Id, c.Phone, c.Mobile }).ToListAsync(ct))
                .Where(c => Digits(c.Phone).Contains(digits) || Digits(c.Mobile).Contains(digits)).Select(c => c.Id).Take(PerKind).ToList() : [];
        var found = await contacts
            .Where(c => byNumber.Contains(c.Id) || EF.Functions.ILike(c.Name, like, "\\") || EF.Functions.ILike(c.Position, like, "\\") || EF.Functions.ILike(c.Email, like, "\\") || EF.Functions.ILike(c.Phone, like, "\\") || EF.Functions.ILike(c.Mobile, like, "\\"))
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
