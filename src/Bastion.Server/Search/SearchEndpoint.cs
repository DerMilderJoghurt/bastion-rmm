using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Favorites;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Bastion.Server.Vulnerabilities;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Search;

/// <summary>
/// Globale Suche (Strg+K, ab 0.25.0): Kunden, Standorte, Geräte, Benutzer und Gruppen, seit 0.70.0 auch Ansprechpartner, CVE-Nummern,
/// einzelne Einstellungen und Rechte, seit 0.70.4 auch Zuweisungen, dazu Geräte, Kunden und Standorte über Tags, eigene Felder, Notizen und Gerätekategorien.
/// Seit 0.76.1 kommen die Bereiche aus <see cref="SearchAreas"/>: Jeder lässt sich über „/“ einzeln durchsuchen und im Profil abschalten.
/// Liefert nur, was der angemeldete Benutzer sehen darf.
/// </summary>
public static class SearchEndpoint
{
    public const int PerKind = 8;
    /// <summary>Treffer, wenn nur ein Bereich durchsucht wird.</summary>
    public const int PerArea = 60;

    /// <param name="Links">Knöpfe unter dem gewählten Treffer.</param>
    public sealed record Hit(string Kind, string Title, string? Sub, string Href, bool? Online = null, IReadOnlyList<Badge>? Badges = null, IReadOnlyList<Link>? Links = null, DeviceIcon? Look = null, bool Star = false);
    /// <param name="Tone">on, off, critical, high, medium, low oder leer.</param>
    public sealed record Badge(string Text, string Tone = "");
    /// <param name="Kind">phone oder mail.</param>
    public sealed record Link(string Kind, string Text, string Href);

    /// <summary>Was alle Bereiche für eine Suche brauchen.</summary>
    /// <param name="Take">Treffer je Art: wenige in der normalen Suche, mehr in einem gewählten Bereich.</param>
    /// <param name="Single">Der Benutzer hat genau diesen Bereich gewählt. Ohne Eingabe zeigt er dann seine ersten Einträge.</param>
    /// <param name="Starred">Favoriten je Art, sie stehen bei gleich guten Treffern oben.</param>
    /// <param name="OnlyStarred">Nur Favoriten.</param>
    internal sealed record Request(string Text, List<SearchWord> Words, int Take, bool Single, ILookup<string, Guid> Starred, bool OnlyStarred, BastionDbContext Db, EffectiveAccess Access, AgentConnectionTracker Tracker, IServiceProvider Services)
    {
        public string[] Likes { get; } = [.. Words.Select(w => w.Like)];
        public List<Guid> Stars(string kind) => [.. Starred[kind]];
    }

    public static IEndpointRouteBuilder MapSearch(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/search/areas", async (UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            var (access, (normal, menu)) = (await users.GetAsync(ct), await HiddenAsync(users, db, ct));
            return Results.Json(SearchAreas.All.Where(a => a.May(access)).Select(a => new { a.Key, a.Label, a.Slug, a.Icon, a.Hint, Normal = a.Normal && !normal.Contains(a.Key), Menu = !menu.Contains(a.Key) }));
        });
        // Das Suchfeld in den Einstellungen (ab 0.97.0): nach Seiten geordnet, mit dem Stand jedes Schalters. Seit 0.98.0 auch Rechte und Seiten außerhalb der Einstellungen.
        app.MapGet("/api/search/settings", async (string? q, UserAccess users, SettingsIndex index, CancellationToken ct) =>
            Results.Json(FindSettings((q ?? "").Trim(), await users.GetAsync(ct), index.All)));
        app.MapGet("/api/search", async (string? q, string? area, int? stage, UserAccess users, BastionDbContext db, FavoriteStars favorites, AgentConnectionTracker tracker, HttpContext http, CancellationToken ct) =>
        {
            var text = (q ?? "").Trim();
            var access = await users.GetAsync(ct);
            var single = SearchAreas.Find(area);
            if (text.Length > 100 || single is null && (text.Length == 0 || area is not null) || single?.May(access) == false) return Results.Json(Array.Empty<Hit>());
            var (normal, menu) = await HiddenAsync(users, db, ct);
            // Ganz ausgeschaltet heißt: Der Bereich taucht nirgends auf.
            if (single is not null && menu.Contains(single.Key)) return Results.Json(Array.Empty<Hit>());
            HashSet<string> areas = single is not null ? [single.Key]
                : [.. SearchAreas.All.Where(a => a.Normal && a.Stage == (stage ?? 1) && text.Length >= a.MinLength && a.May(access) && !normal.Contains(a.Key)).Select(a => a.Key)];
            if (areas.Count == 0) return Results.Json(Array.Empty<Hit>());
            // Jedes Wort muss passen, egal an welcher Stelle und in welcher Reihenfolge (ab 0.70.4).
            var words = await SearchWords.LoadAsync(db, text, access.HasGlobal(Permissions.AssignmentsView) && areas.Overlaps([SearchAreas.Device, SearchAreas.Site, SearchAreas.Customer]) ? http.RequestServices.GetRequiredService<AssignmentReview>() : null, ct);
            var stars = (await favorites.AllAsync(ct)).Keys.ToLookup(k => k.Kind, k => k.Id);
            var request = new Request(text, words, single is null ? PerKind : PerArea, single is not null, stars, single?.Key == SearchAreas.Favorite, db, access, tracker, http.RequestServices);
            return Results.Json(await FindAsync(request, request.OnlyStarred ? [SearchAreas.Device, SearchAreas.Customer, SearchAreas.Assignment, SearchAreas.Package] : areas, ct));
        });
        return app;
    }

    public sealed record SettingHit(string Title, string Href, string? State = null, string? Tone = null);
    /// <param name="Place">„Gruppe › Seite“, schon übersetzt.</param>
    public sealed record SettingPlace([property: AsIs] string Place, IReadOnlyList<SettingHit> Hits);

    private const string Roles = "/settings/roles";

    internal static IReadOnlyList<SettingPlace> FindSettings(string text, EffectiveAccess access, IEnumerable<SettingEntry> entries)
    {
        if (text.Length is 0 or > 100) return [];
        static string Said(string place) => string.Join(" › ", place.Split(" › ").Select(Texts.Say));
        var found = entries.Where(e => access.HasGlobal(e.Permission) && e.Matches(text)).OrderByDescending(e => SettingEntry.Matches($"{e.Title} {Texts.Say(e.Title)}", text)).ToList();
        // Was bei seinem Thema steht und nicht in den Einstellungen, kommt am Ende in einen eigenen Block (ab 0.98.0).
        var away = found.Where(e => SettingsMenu.Find(e.Path) is null).Select(e => new SettingHit(Said($"{e.Place} › {e.Title}"), e.Href, e.State, e.Tone))
            .Concat(SettingsMenu.Outside.Where(p => p.May(access) && SettingEntry.Matches($"{p.Name} {p.Words} {Said(p.Name)}", text)).OrderByDescending(p => SettingEntry.Matches($"{p.Name} {Said(p.Name)}", text)).Select(p => new SettingHit(Said(p.Name), p.Path))).ToList();
        found.RemoveAll(e => SettingsMenu.Find(e.Path) is null);
        var places = found.GroupBy(e => e.Place).Select(g => new SettingPlace(Said(g.Key), [.. g.Select(e => new SettingHit(e.Title, e.Href, e.State, e.Tone))]));
        // Seiten, auf denen kein einzelner Schalter passt, etwa „Rollen & Rechte“.
        var pages = SettingsMenu.For(access).SelectMany(g => g.Pages.Select(p => (Place: $"{g.Title} › {p.Title}", Page: p)))
            .Where(x => found.All(e => e.Place != x.Place) && SettingEntry.Matches($"{x.Place} {x.Page.Words} {Said(x.Place)}", text)).Select(x => new SettingPlace(Said(x.Place), [new(x.Page.Title, x.Page.Href(access)!)])).ToList();
        // Rechte stehen auf der Seite jeder Rolle, der Treffer führt zu den Rollen.
        List<SettingHit> rights = access.HasGlobal(Permissions.UsersViewRoles) ? [.. Permissions.All.Where(p => SettingEntry.Matches($"{p.Name} {Texts.Say(p.Name)}", text)).Take(PerKind).Select(p => new SettingHit(p.Name, $"{Roles}?tab=vergleichen#recht={p.Key}", "Recht"))] : [];
        if (rights.Count > 0)
        {
            var place = Said(SettingsMenu.Place(Roles, ""));
            var page = pages.FindIndex(p => p.Place == place);
            if (page >= 0) pages[page] = new(place, [.. pages[page].Hits, .. rights]); else pages.Add(new(place, rights));
        }
        if (away.Count > 0) pages.Add(new(Texts.Say("Außerhalb der Einstellungen"), away));
        return [.. places, .. pages];
    }

    private static async Task<(string[] Normal, string[] Menu)> HiddenAsync(UserAccess users, BastionDbContext db, CancellationToken ct)
        => users.UserId is { } id && await db.Users.AsNoTracking().Where(u => u.Id == id).Select(u => new { u.SearchHidden, u.SlashHidden }).FirstOrDefaultAsync(ct) is { } u ? (u.SearchHidden, u.SlashHidden) : ([], []);

    internal static async Task<List<Hit>> FindAsync(Request s, IReadOnlySet<string> areas, CancellationToken ct)
    {
        var (hits, access, db) = (new List<Hit>(), s.Access, s.Db);
        bool On(string area) => areas.Contains(area) && SearchAreas.Find(area)!.May(access);

        if (On(SearchAreas.Vulnerability)) await VulnerabilitiesAsync(hits, s, ct);
        var contacts = On(SearchAreas.Contact) ? await ContactsAsync(s, ct) : [];
        // Wer eine Nummer eintippt, sucht den Anrufer.
        var byNumber = Digits(s.Text).Length >= 4;
        if (byNumber) hits.AddRange(contacts);
        var (devices, named) = On(SearchAreas.Device) ? await DevicesAsync(s, ct) : ([], false);
        var customers = On(SearchAreas.Customer) ? await CustomersAsync(s, ct) : [];
        // Meint die Eingabe eher den Kunden als eines seiner Geräte, steht er zuerst da.
        var customerFirst = !named && customers.Any(c => s.Words.All(w => SearchWords.Has(c.Title, w.Text)));
        hits.AddRange(customerFirst ? customers.Concat(devices) : devices.Concat(customers));
        if (On(SearchAreas.Site)) hits.AddRange(await SitesAsync(s, ct));
        if (!byNumber) hits.AddRange(contacts);
        if (On(SearchAreas.Alarm) || On(SearchAreas.Check)) hits.AddRange(await SearchMore.ChecksAsync(s, On(SearchAreas.Alarm), On(SearchAreas.Check), ct));
        if (On(SearchAreas.Assignment)) hits.AddRange(await AssignmentsAsync(s, ct));
        if (On(SearchAreas.Package)) hits.AddRange(await SearchMore.PackagesAsync(s, ct));
        if (On(SearchAreas.Vm)) hits.AddRange(await SearchMore.GuestsAsync(s, ct));
        if (On(SearchAreas.Software)) hits.AddRange(await SearchMore.GroupedAsync(s, SearchAreas.Software, "software", ct));
        if (On(SearchAreas.Service)) hits.AddRange(await SearchMore.GroupedAsync(s, SearchAreas.Service, "services", ct));
        if (On(SearchAreas.Failure)) hits.AddRange(await SearchMore.FailuresAsync(s, ct));
        if (On(SearchAreas.Setting))
            hits.AddRange(s.Services.GetRequiredService<SettingsIndex>().All.Where(e => access.HasGlobal(e.Permission) && (s.Text.Length == 0 || e.Matches(s.Text))).OrderByDescending(e => SettingEntry.Matches(e.Title, s.Text)).Take(s.Take)
                .Select(e => new Hit("setting", e.Title, e.Sub, e.Href, Badges: e.State is { } state ? [new(state, e.Tone)] : null)));
        if (On(SearchAreas.Permission))
            hits.AddRange(Permissions.All.Where(p => s.Text.Length == 0 || SettingEntry.Matches(p.Name, s.Text)).Take(s.Take).Select(p => new Hit("permission", p.Name, $"Einstellungen › Rollen & Rechte › {p.Area}", $"{Roles}?tab=vergleichen#recht={p.Key}")));
        if (On(SearchAreas.User))
        {
            var people = db.Users.AsNoTracking();
            foreach (var w in s.Words) people = people.Where(u => EF.Functions.ILike(u.Username, w.Like, "\\") || EF.Functions.ILike(u.DisplayName, w.Like, "\\") || EF.Functions.ILike(u.Email, w.Like, "\\"));
            hits.AddRange((await people.OrderBy(u => u.Username).Take(s.Take).Select(u => new { u.Id, u.Username, u.DisplayName, u.Disabled }).ToListAsync(ct))
                .Select(u => new Hit("user", string.IsNullOrEmpty(u.DisplayName) ? u.Username : u.DisplayName, u.Username + (u.Disabled ? " · deaktiviert" : ""), $"/settings/users/{u.Id}")));
        }
        if (On(SearchAreas.Role))
            hits.AddRange((await db.Roles.AsNoTracking().Where(g => s.Likes.All(l => EF.Functions.ILike(g.Name, l, "\\"))).OrderBy(g => g.Name).Take(s.Take).Select(g => new { g.Id, g.Name }).ToListAsync(ct))
                .Select(g => new Hit("role", g.Name, "Rolle", $"/settings/roles/{g.Id}")));
        if (On(SearchAreas.Tag)) hits.AddRange(await SearchMore.TagsAsync(s, ct));
        if (On(SearchAreas.Field)) hits.AddRange(await SearchMore.FieldsAsync(s, ct));
        if (On(SearchAreas.Talk)) hits.AddRange(await SearchMore.TalksAsync(s, ct));
        if (On(SearchAreas.Token)) hits.AddRange(await SearchMore.TokensAsync(s, ct));
        if (On(SearchAreas.Inventory)) hits.AddRange(await SearchMore.InventoryAsync(s, ct));
        if (On(SearchAreas.Feed)) hits.AddRange(await SearchMore.FeedAsync(s, ct));
        return hits;
    }

    private static async Task<List<Hit>> AssignmentsAsync(Request s, CancellationToken ct)
    {
        var (rules, stars) = (s.Db.AssignmentRules.AsNoTracking().Where(r => r.PilotOf == null), s.Stars(FavoriteKinds.Assignment));
        if (s.OnlyStarred) rules = rules.Where(r => stars.Contains(r.Id));
        foreach (var w in s.Words) rules = rules.Where(r => EF.Functions.ILike(r.Name, w.Like, "\\") || r.Tags.Any(t => EF.Functions.ILike(t, w.Like, "\\")));
        return (await rules.OrderByDescending(r => stars.Contains(r.Id)).ThenBy(r => r.Name).Take(s.Take).Select(r => new { r.Id, r.Name, r.Tags, r.Active }).ToListAsync(ct))
            .Select(r => new Hit("assignment", r.Name, string.Join(" · ", r.Tags.Prepend("Zuweisung")), $"/assignments/{r.Id}", Badges: r.Active ? null : [new("AUS", "off")], Star: stars.Contains(r.Id))).ToList();
    }

    /// <summary>Geräte und Netzwerkgeräte. Named: Mindestens eines heißt so wie eines der Wörter, sonst passt nur Kunde, Notiz und so weiter.</summary>
    private static async Task<(List<Hit> Hits, bool Named)> DevicesAsync(Request s, CancellationToken ct)
    {
        var (words, likes, db, access, tracker) = (s.Words, s.Likes, s.Db, s.Access, s.Tracker);
        var (stars, networkStars) = (s.Stars(FavoriteKinds.Device), s.Stars(FavoriteKinds.Network));
        var agents = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView);
        var network = NetworkDeviceService.Filter(db.NetworkDevices.AsNoTracking(), access);
        if (s.OnlyStarred) (agents, network) = (agents.Where(a => stars.Contains(a.Id)), network.Where(d => networkStars.Contains(d.Id)));
        var networkTypes = AgentEntity.NetworkTypes;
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
                || (w.Notebook && (a.DeviceTypeOverride ?? a.DeviceType) != "Server" && !networkTypes.Contains(a.DeviceTypeOverride ?? a.DeviceType) && a.IsLaptop == true)
                || (w.Workstation && (a.DeviceTypeOverride ?? a.DeviceType) != "Server" && !networkTypes.Contains(a.DeviceTypeOverride ?? a.DeviceType) && a.IsLaptop != true)
                || w.NetworkTypes.Contains(a.DeviceTypeOverride!) || (a.DeviceTypeOverride == null || networkTypes.Contains(a.DeviceTypeOverride)) && w.NetworkTypes.Contains(a.DeviceType!));
            network = network.Where(d => EF.Functions.ILike(d.Name, w.Like, "\\") || EF.Functions.ILike(d.Host, w.Like, "\\") || (d.Ip != null && EF.Functions.ILike(d.Ip, w.Like, "\\")) || (d.Mac != null && EF.Functions.ILike(d.Mac, w.Like, "\\"))
                || EF.Functions.ILike(d.Customer!.Name, w.Like, "\\") || (d.Site != null && EF.Functions.ILike(d.Site.Name, w.Like, "\\"))
                || wide && (EF.Functions.ILike(d.Notes, w.Like, "\\") || d.Tags.Any(t => EF.Functions.ILike(t, w.Like, "\\")))
                || w.Ids.Contains(d.Id) || w.KindList.Contains(d.Kind));
        }
        // Zuerst, wessen Name passt, dann alles, was über Kunde, Notiz, Tag und so weiter dazukommt.
        var found = await agents.OrderByDescending(a => likes.All(l => EF.Functions.ILike(a.Hostname, l, "\\"))).ThenByDescending(a => likes.Any(l => EF.Functions.ILike(a.Hostname, l, "\\"))).ThenByDescending(a => stars.Contains(a.Id)).ThenBy(a => a.Hostname).Take(s.Take)
            .Select(a => new { a.Id, a.Hostname, a.SystemHostname, a.OsPlatform, a.OsDescription, a.DeviceType, a.DeviceTypeOverride, a.IsLaptop, a.LastUser, a.SerialNumber, a.Notes, a.Tags, Customer = a.Site != null ? a.Site.Customer!.Name : null, Site = a.Site != null ? a.Site.Name : null })
            .ToListAsync(ct);
        var hits = found.Select(d =>
        {
            var kind = NetworkDeviceKinds.ForAgent(d.OsPlatform, d.DeviceType, d.DeviceTypeOverride, d.IsLaptop);
            string?[] seen = [d.SystemHostname, d.Customer ?? "Nicht zugeordnet", d.Site, d.OsDescription];
            return new Hit("device", d.Hostname, Sub(seen.Concat(Why(words, d.Id, [d.Hostname, .. seen], d.Tags, d.Notes, kind.Label, ("Benutzer", string.IsNullOrEmpty(d.LastUser) ? null : DeviceSessions.Full(d.LastUser, d.SystemHostname ?? d.Hostname)), ("Seriennummer", d.SerialNumber)))),
                $"/devices/{d.Id}", tracker.IsConnected(d.Id), Look: kind.View, Star: stars.Contains(d.Id));
        }).ToList();
        var others = await network.OrderByDescending(d => likes.All(l => EF.Functions.ILike(d.Name, l, "\\"))).ThenByDescending(d => likes.Any(l => EF.Functions.ILike(d.Name, l, "\\"))).ThenByDescending(d => networkStars.Contains(d.Id)).ThenBy(d => d.Name).Take(s.Take)
            .Select(d => new { Device = d, Customer = d.Customer!.Name, Site = d.Site != null ? d.Site.Name : null }).ToListAsync(ct);
        hits.AddRange(others.Select(d =>
        {
            var kind = NetworkDeviceKinds.Find(d.Device.Kind);
            string?[] seen = [d.Customer, d.Site, kind.Label, d.Device.Host];
            return new Hit("device", d.Device.Name, Sub(seen.Concat(Why(words, d.Device.Id, [d.Device.Name, .. seen], d.Device.Tags, d.Device.Notes, null, ("MAC", d.Device.Mac)))),
                $"/network-devices/{d.Device.Id}", d.Device.Online == true && d.Device.MonitorId is { } m && tracker.IsConnected(m), Look: kind.View, Star: networkStars.Contains(d.Device.Id));
        }));
        return (hits, hits.Any(h => words.Any(w => SearchWords.Has(h.Title, w.Text))));
    }

    private static async Task<List<Hit>> CustomersAsync(Request s, CancellationToken ct)
    {
        var (words, likes, stars) = (s.Words, s.Likes, s.Stars(FavoriteKinds.Customer));
        var customers = UserAccess.FilterCustomers(s.Db.Customers.AsNoTracking(), s.Access, Permissions.CustomersView);
        if (s.OnlyStarred) customers = customers.Where(c => stars.Contains(c.Id));
        foreach (var w in words)
        {
            var wide = SearchWords.IsWide(w.Text);
            customers = customers.Where(c => EF.Functions.ILike(c.Name, w.Like, "\\") || w.Ids.Contains(c.Id)
                || wide && (EF.Functions.ILike(c.Number, w.Like, "\\") || EF.Functions.ILike(c.Matchcode, w.Like, "\\") || EF.Functions.ILike(c.City, w.Like, "\\") || EF.Functions.ILike(c.Notes, w.Like, "\\") || c.Tags.Any(t => EF.Functions.ILike(t, w.Like, "\\"))));
        }
        var found = await customers.OrderByDescending(c => likes.All(l => EF.Functions.ILike(c.Name, l, "\\"))).ThenByDescending(c => stars.Contains(c.Id)).ThenBy(c => c.Name).Take(s.Take)
            .Select(c => new { c.Id, c.Name, c.Number, c.Matchcode, c.City, c.Notes, c.Tags }).ToListAsync(ct);
        return found.Select(c => new Hit("customer", c.Name, Sub(new[] { "Kunde" }.Concat(Why(words, c.Id, [c.Name], c.Tags, c.Notes, null, ("Nummer", c.Number), ("Kurzname", c.Matchcode), ("Ort", c.City)))), $"/customers/{c.Id}", Star: stars.Contains(c.Id))).ToList();
    }

    private static async Task<List<Hit>> SitesAsync(Request r, CancellationToken ct)
    {
        var (words, likes) = (r.Words, r.Likes);
        var allowed = r.Access.CustomerIds(Permissions.CustomersViewSites)?.ToList();
        var sites = r.Db.Sites.AsNoTracking().Where(s => allowed == null || allowed.Contains(s.CustomerId));
        foreach (var w in words)
        {
            var wide = SearchWords.IsWide(w.Text);
            sites = sites.Where(s => EF.Functions.ILike(s.Name, w.Like, "\\") || EF.Functions.ILike(s.Customer!.Name, w.Like, "\\") || w.Ids.Contains(s.Id)
                || wide && (EF.Functions.ILike(s.Address, w.Like, "\\") || EF.Functions.ILike(s.Phone, w.Like, "\\") || EF.Functions.ILike(s.Email, w.Like, "\\") || EF.Functions.ILike(s.Notes, w.Like, "\\") || s.Tags.Any(t => EF.Functions.ILike(t, w.Like, "\\"))));
        }
        // Passt nur der Name des Kunden, steht der schon da, seine Standorte sind dann keine eigenen Treffer.
        if (!r.Single) sites = sites.Where(s => !likes.All(l => EF.Functions.ILike(s.Customer!.Name, l, "\\")) || likes.Any(l => EF.Functions.ILike(s.Name, l, "\\")));
        return (await sites.OrderByDescending(s => likes.Any(l => EF.Functions.ILike(s.Name, l, "\\"))).ThenBy(s => s.Name).Take(r.Take).Select(s => new { s.Id, s.Name, s.Address, s.Phone, s.Email, s.Notes, s.Tags, Customer = s.Customer!.Name }).ToListAsync(ct))
            .Select(s => new Hit("site", s.Name, Sub(new[] { "Standort", s.Customer }.Concat(Why(words, s.Id, [s.Name, s.Customer], s.Tags, s.Notes, null, ("Anschrift", s.Address), ("Telefon", s.Phone), ("E-Mail", s.Email)))), $"/sites/{s.Id}")).ToList();
    }

    internal static string Sub(IEnumerable<string?> parts) => string.Join(" · ", parts.Where(s => !string.IsNullOrEmpty(s)));

    /// <summary>Warum ein Treffer dabei ist, für die Wörter, die man ihm sonst nicht ansieht: „Tag: Kasse“, „Notiz: … steht im Keller …“.</summary>
    internal static IEnumerable<string> Why(IReadOnlyList<SearchWord> words, Guid id, IReadOnlyList<string?> seen, IEnumerable<string> tags, string? notes, string? kind, params (string Label, string? Text)[] more)
        => words.Where(w => !seen.Any(s => SearchWords.Has(s, w.Text))).Select(w =>
            tags.FirstOrDefault(t => SearchWords.Has(t, w.Text)) is { } tag ? $"Tag: {tag}"
            : w.Places.GetValueOrDefault(id) is { } place ? place
            : more.FirstOrDefault(m => SearchWords.Has(m.Text, w.Text)) is { Label: not null } hit ? $"{hit.Label}: {SearchWords.Snippet(hit.Text!, w.Text)}"
            : kind is not null && SearchWords.Has(kind, w.Text) ? kind
            : SearchWords.Has(notes, w.Text) ? $"Notiz: {SearchWords.Snippet(notes!, w.Text)}" : null).OfType<string>().Distinct();

    private static async Task<List<Hit>> ContactsAsync(Request s, CancellationToken ct)
    {
        var (text, words, db, access) = (s.Text, s.Words, s.Db, s.Access);
        var allowed = access.CustomerIds(Permissions.CustomersViewContacts)?.ToList();
        var contacts = db.CustomerContacts.AsNoTracking().Where(c => allowed == null || allowed.Contains(c.CustomerId));
        var digits = Digits(text);
        // Nummern stehen mit Leerzeichen, Klammern oder +49 da, gesucht wird nach den Ziffern.
        List<Guid> byNumber = digits.Length >= 4 && text.All(c => char.IsAsciiDigit(c) || " +-/()".Contains(c))
            ? (await contacts.Where(c => c.Phone != "" || c.Mobile != "").Select(c => new { c.Id, c.Phone, c.Mobile }).ToListAsync(ct))
                .Where(c => Digits(c.Phone).Contains(digits) || Digits(c.Mobile).Contains(digits)).Select(c => c.Id).Take(s.Take).ToList() : [];
        var number = byNumber.Count > 0;
        var query = contacts.Where(c => number && byNumber.Contains(c.Id));
        if (!number)
        {
            query = contacts;
            foreach (var w in words)
                query = query.Where(c => EF.Functions.ILike(c.Name, w.Like, "\\") || EF.Functions.ILike(c.Position, w.Like, "\\") || EF.Functions.ILike(c.Email, w.Like, "\\") || EF.Functions.ILike(c.Phone, w.Like, "\\") || EF.Functions.ILike(c.Mobile, w.Like, "\\")
                    || db.Customers.Any(x => x.Id == c.CustomerId && EF.Functions.ILike(x.Name, w.Like, "\\")));
            // Der Name des Kunden allein meint nicht jeden Ansprechpartner dort.
            var likes = s.Likes;
            if (!s.Single) query = query.Where(c => !db.Customers.Any(x => x.Id == c.CustomerId && likes.All(l => EF.Functions.ILike(x.Name, l, "\\"))) || likes.Any(l => EF.Functions.ILike(c.Name, l, "\\")));
        }
        var found = await query
            .OrderBy(c => c.Name).Take(s.Take)
            .Select(c => new { c.Name, c.Position, c.Email, c.Phone, c.Mobile, c.CustomerId, Customer = db.Customers.Where(x => x.Id == c.CustomerId).Select(x => x.Name).FirstOrDefault(), Site = db.Sites.Where(x => x.Id == c.SiteId).Select(x => x.Name).FirstOrDefault() })
            .ToListAsync(ct);
        return found.Select(c => new Hit("contact", c.Name, string.Join(" · ", new[] { c.Position, c.Customer, c.Site }.Where(x => !string.IsNullOrEmpty(x))), $"/customers/{c.CustomerId}?tab=contacts",
            Links: [.. new[] { c.Phone, c.Mobile }.Where(n => Digits(n).Length > 2).Distinct().Select(n => new Link("phone", n, "tel:" + (n.TrimStart().StartsWith('+') ? "+" : "") + Digits(n.Replace("(0)", "", StringComparison.Ordinal)))),
                .. c.Email.Contains('@') ? [new Link("mail", "E-Mail", "mailto:" + Uri.EscapeDataString(c.Email).Replace("%40", "@", StringComparison.Ordinal))] : Array.Empty<Link>()])).ToList();
    }

    private static string Digits(string text) => string.Concat(text.Where(char.IsAsciiDigit));

    private static async Task VulnerabilitiesAsync(List<Hit> hits, Request s, CancellationToken ct)
    {
        var (db, access, tracker) = (s.Db, s.Access, s.Tracker);
        if (CveId.Range(s.Text) is not { } range)
        {
            // Ohne Nummer zeigt der gewählte Bereich die schlimmsten Funde. Nach Programmen sucht die Seite selbst.
            if (!s.Single) return;
            if (s.Text.Length > 0) { hits.Add(new("action", $"Unter „Sicherheit“ nach „{s.Text}“ suchen", "Programme und Geräte mit Schwachstellen", $"/security?q={Uri.EscapeDataString(s.Text)}")); return; }
            range = [(0, long.MaxValue)];
        }
        // Höchstens vier Bereiche: 4- bis 7-stellige Nummern.
        var (a, b, c, d) = (At(0), At(1), At(2), At(3));
        (long From, long To) At(int i) => i < range.Count ? range[i] : (0, 0);
        var devices = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.VulnerabilitiesView)
            .Select(x => new { x.Id, x.Hostname, Customer = x.Site != null ? x.Site.Customer!.Name : null }).ToDictionaryAsync(x => x.Id, ct);
        var exact = range.Count > 0 && range[0].To - range[0].From == 1 ? range[0].From : 0;
        var known = await db.VulnCves.AsNoTracking()
            .Where(x => x.Id >= a.From && x.Id < a.To || x.Id >= b.From && x.Id < b.To || x.Id >= c.From && x.Id < c.To || x.Id >= d.From && x.Id < d.To)
            .Where(x => x.Id == exact || db.VulnFindings.Any(f => f.Cve == x.Id))
            .OrderByDescending(x => x.Id == exact).ThenByDescending(x => x.Severity).ThenByDescending(x => x.Score).ThenBy(x => x.Id).Take(s.Text.Length == 0 ? 20 : s.Take)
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
                count == 1 ? "1 Gerät betroffen" : $"{count} Geräte betroffen" }.Where(x => x is not null));
            var text = CveId.Text(cve.Id);
            hits.Add(new("vulnerability", text, sub, $"/security?q={text}&unfixed=true", Badges: badges));
            if (cve.Id != exact || count == 0) continue;
            hits.AddRange(affected.GroupBy(x => x.Agent).Select(g => (Device: devices[g.Key], Programs: g.Select(p => p.Version.Length > 0 && !p.Program.Contains(p.Version, StringComparison.Ordinal) ? $"{p.Program} {p.Version}" : p.Program).Distinct().ToList()))
                .OrderBy(x => x.Device.Hostname, StringComparer.OrdinalIgnoreCase).Take(s.Take)
                .Select(x => new Hit("affected", x.Device.Hostname, string.Join(" · ", new[] { x.Device.Customer ?? "Nicht zugeordnet" }.Concat(x.Programs.Take(2))), $"/devices/{x.Device.Id}?tab=vulnerabilities&q={text}&unfixed=true", tracker.IsConnected(x.Device.Id))));
            hits.Add(new("action", count == 1 ? "Unter „Sicherheit“ öffnen" : $"Alle {count} unter „Sicherheit“ öffnen", "Liste mit Filter auf diese CVE", $"/security?q={text}&unfixed=true#geraete"));
        }
    }

    internal static string EscapeLike(string text) => text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
