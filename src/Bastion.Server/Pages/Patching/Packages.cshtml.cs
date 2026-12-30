using System.Globalization;
using System.Text;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.OwnPackages;
using Bastion.Server.Packages;
using Bastion.Server.Pages.Audit;
using Bastion.Server.Patching;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using static Bastion.Server.Pages.Patching.IndexModel;

namespace Bastion.Server.Pages.Patching;

/// <summary>
/// Programmpakete im Patchmanagement (ab 0.99.0): Katalog, Konfiguration, Ausnahmen und History je Paketquelle. Die Reiter zeichnet packages.js.
/// Ansehen darf, wer Updates sieht. Direkt installieren braucht dasselbe Recht wie am Gerät, Konfigurationen und Ausnahmen gelten für alle Kunden und brauchen das Recht fürs Patchmanagement.
/// </summary>
[RequirePermission(Permissions.Any.UpdatesView)]
[HandlerPermission(Permissions.UpdatesView, "History", "Export")]
[HandlerPermission(Permissions.UpdatesViewCatalog, "Catalog", "Values", "Versions", "Configs", "Exceptions", "Reported")]
[HandlerPermission(Permissions.UpdatesViewOwn, "OwnList", "OwnPackage")]
public sealed partial class PackagesModel(BastionDbContext db, UserAccess userAccess, PackageService packages, PackageCatalog catalog, ExtensionCatalog extensions, AgentConnectionTracker tracker, OwnPackageService ownPackages, OwnOrders ownOrders, OwnUploads ownUploads, OwnFiles ownFiles, OwnSettings ownSettings, AuditLog audit, TimeProvider time) : PageModel
{
    public const int MaxPublishers = 500;
    public static readonly IReadOnlyList<(string Key, string Label, string Icon)> Tabs =
    [
        ("catalog", "Katalog", "M4 6h16M4 12h16M4 18h16"),
        ("configs", "Konfiguration", "M4 7h10M18 7h2M4 17h2M10 17h10M14 7a2 2 0 1 0 4 0 2 2 0 0 0-4 0zM6 17a2 2 0 1 0 4 0 2 2 0 0 0-4 0z"),
        ("exceptions", "Ausnahmen", "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM5.700 5.700l12.600 12.600"),
        ("history", "History", "M12 21a9 9 0 1 0-8.500-6M3 20v-5h5M12 8v5l3 2"),
    ];

    /// <summary>Welches Recht ein Reiter braucht (ab 0.107.0).</summary>
    public static string RightOf(PackageSource source, string tab) => tab == "history" ? Permissions.UpdatesView : tab == "catalog" && source.Own ? Permissions.UpdatesViewOwn : Permissions.UpdatesViewCatalog;
    /// <summary>Die Reiter, die dieser Benutzer sehen darf.</summary>
    public IReadOnlyList<(string Key, string Label, string Icon)> Shown { get; private set; } = [];

    /// <summary>Worin die Suche im Katalog nachsieht.</summary>
    public static IReadOnlyList<(string Key, string Label)> SearchIn(PackageSource source) => source.Key switch
    {
        "apt" or "dnf" => [("all", "Überall"), ("name", "Name"), ("description", "Beschreibung"), ("origin", "Paketquelle")],
        "brew" or "flatpak" or "snap" => [("all", "Überall"), ("name", "Name"), ("id", "Paket-ID"), ("description", "Beschreibung")],
        _ => [("all", "Überall"), ("name", "Name"), ("id", "Paket-ID"), ("moniker", "Kurzname"), ("publisher", "Hersteller"), ("tag", "Schlagwort"), ("command", "Befehl")],
    };

    public PackageSource Source { get; private set; } = null!;
    public string Tab { get; private set; } = "catalog";
    public bool CanManage { get; private set; }
    public bool CanRefresh { get; private set; }
    public bool CanOwnDelete { get; private set; }
    public bool CanInstall { get; private set; }
    /// <summary>Parameter starten beliebige Programme mit allen Rechten, das ist so viel wie eine Remote-Shell.</summary>
    public bool CanParameters { get; private set; }

    private string By => User.FindFirst("bastion:display")?.Value ?? User.Identity?.Name ?? "";
    private static JsonResult Answer(bool ok, string message, Guid? id = null) => new(new { ok, message = Texts.Say(message), id });
    /// <summary>Eigene Pakete hochladen, ändern und freigeben.</summary>
    public bool CanOwn { get; private set; }
    /// <summary>Abstand der Kataloge ansehen.</summary>
    public bool CanCatalogs { get; private set; }
    /// <summary>Speicherorte einstellen.</summary>
    public bool CanStores { get; private set; }
    private static JsonResult Denied(string right) => new(new { ok = false, message = Texts.Say($"Dafür fehlt das Recht „{Permissions.LabelOf(right)}“.") }) { StatusCode = StatusCodes.Status403Forbidden };
    private async Task<bool> MayAsync(string right, CancellationToken ct) => (await userAccess.GetAsync(ct)).HasGlobal(right);
    private static long Ms(DateTimeOffset at) => at.ToUnixTimeMilliseconds();
    private static List<string> Split(string? list) => [.. (list ?? "").Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase)];
    private static bool Fits(AssignmentTarget t) => t.Type is "patch" or "all";
    private PackageSource? Of(string? source) => PackageRules.Find(extensions, source ?? "winget");
    private const string NoSource = "Diese Paketquelle gibt es nicht.";

    public async Task<IActionResult> OnGetAsync(string? source, string? tab, CancellationToken ct)
    {
        // Ist eine Erweiterung aus, gibt es auch ihren Punkt nicht mehr.
        if (Of(source) is not { } found) return RedirectToPage("/Patching/Packages", new { source = "winget" });
        var access = await userAccess.GetAsync(ct);
        Shown = [.. Tabs.Where(t => access.HasAny(RightOf(found, t.Key)))];
        if (Shown.Count == 0)
        {
            // Ohne Wunsch die erste Quelle, an der es etwas zu sehen gibt, sonst zu den Windows Updates.
            if (source is not null) return Forbid();
            return PackageRules.Sources(extensions).FirstOrDefault(s => Tabs.Any(t => access.HasAny(RightOf(s, t.Key)))) is { } other ? RedirectToPage(new { source = other.Key }) : RedirectToPage("/Patching/Index");
        }
        if (Tabs.Any(t => t.Key == tab)) Tab = tab!;
        else if (Shown.All(t => t.Key != Tab)) Tab = Shown[0].Key;
        if (Shown.All(t => t.Key != Tab)) return Forbid();
        (Source, CanManage, CanInstall, CanParameters, CanOwn) = (found, access.HasGlobal(tab == "configs" ? Permissions.PatchingManageConfigs : Permissions.PatchingManageExceptions), access.HasAny(Permissions.SoftwareInstallNew), access.HasAny(Permissions.RemoteShell), access.HasGlobal(Permissions.Any.PackagesManage));
        (CanCatalogs, CanStores, CanRefresh, CanOwnDelete) = (access.HasGlobal(Permissions.SettingsCatalogsView), access.HasGlobal(Permissions.SettingsStorage), access.HasGlobal(Permissions.PatchingManageRefresh), access.HasGlobal(Permissions.PackagesManageDelete));
        return Page();
    }

    // ---------- Geräte ----------

    private async Task<List<PackageDevice>> VisibleAsync(EffectiveAccess access, PackageSource source, CancellationToken ct, IReadOnlyCollection<Guid>? only = null)
        => [.. (await packages.DevicesAsync(db, UserAccess.FilterDevices(db.Agents, access, Permissions.Any.UpdatesView).Where(a => a.OsPlatform == source.Platform && a.SmallJson == null && (only == null || only.Contains(a.Id))), ct)).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>Geräte, auf denen sich Pakete dieser Quelle installieren lassen.</summary>
    /// <param name="Has">false = die Paketverwaltung fehlt dort. null = das Gerät hat es noch nicht gemeldet.</param>
    /// <param name="Setup">Sie fehlt, Bastion richtet sie aber vor der ersten Installation ein.</param>
    public sealed record DeviceRow(Guid Id, [property: AsIs] string Name, string Type, [property: AsIs] string? Os, [property: AsIs] string? Customer, Guid? CustomerId, bool Online, long? LastSeen, bool CanInstall, bool? Has, bool Setup, string? Note);

    /// <summary>Warum dort nichts geht oder was vorher noch passiert, null = die Paketverwaltung ist da.</summary>
    private static string? NoteOf(PackageSource from, PackageDevice d, PackageStand stand)
        => stand.Unknown || from.Managers.Any(stand.Managers.Contains) ? null : from.Managers.Any(stand.Setup.Contains) ? $"{from.Label} wird dort zuerst eingerichtet"
            : from.Key == "winget" || from.Latest ? $"Dort fehlt {from.Tool}"
            : !AgentFeatures.Supports(d.Agent, AgentFeatures.PackageSetupMinVersion) ? $"Dort fehlt {from.Label}, zum Einrichten braucht das Gerät mindestens Agent {AgentFeatures.PackageSetupMinVersion}"
            : $"Dort fehlt {from.Label}, und für das Gerät gilt keine Paketquelle";

    /// <param name="source">winget, brew, apt, dnf, flatpak, snap oder die Kennung einer weiteren Paketquelle.</param>
    public async Task<IActionResult> OnGetDevicesAsync(string? source, CancellationToken ct)
    {
        if (Of(source) is not { } from) return Answer(false, NoSource);
        var access = await userAccess.GetAsync(ct);
        var devices = await VisibleAsync(access, from, ct);
        var stands = await packages.StandsAsync(db, [.. devices.Select(d => d.Id)], ct);
        return new JsonResult(new
        {
            ok = true,
            rows = devices.Where(d => from.Platform != "linux" || stands[d.Id].Unknown || stands[d.Id].Managers.Contains(from.Key)).Select(d => new DeviceRow(d.Id, d.Name, d.Type, d.Os, d.Customer is null ? null : d.CustomerName, d.Customer, tracker.IsConnected(d.Id), d.LastSeen is { } seen ? Ms(seen) : null,
                access.Has(Permissions.SoftwareInstallNew, d.Customer), stands[d.Id].Unknown && !from.Own ? null : from.Managers.Any(stands[d.Id].Managers.Contains), from.Managers.Any(stands[d.Id].Setup.Contains), NoteOf(from, d, stands[d.Id]))),
        });
    }

    // ---------- Katalog ----------

    /// <param name="Installed">Auf so vielen der gewählten Geräte ist es installiert.</param>
    /// <param name="Updates">Auf so vielen davon gibt es ein Update.</param>
    /// <param name="Excepted">Eine Ausnahme gilt überall.</param>
    public sealed record CatalogRow([property: AsIs] string Id, [property: AsIs] string Package, [property: AsIs] string Name, [property: AsIs] string Publisher, [property: AsIs] string Description, [property: AsIs] IReadOnlyList<string> Versions, [property: AsIs] IReadOnlyList<string> Systems, [property: AsIs] string Origin,
        int Installed, int Updates, bool Excepted, [property: AsIs] IReadOnlyList<string> Configs, bool Classic);

    /// <summary>Filter des Katalogs. Je Feld ein Wert pro Zeile, ein Ausrufezeichen davor schließt ihn aus.</summary>
    /// <param name="Q">Jedes Wort muss vorkommen, Groß- und Kleinschreibung sind egal.</param>
    /// <param name="Within">all, name, id, moniker, publisher, tag, command, description oder origin.</param>
    /// <param name="Stand">installed, missing oder update, bezogen auf <paramref name="Devices"/>.</param>
    /// <param name="Config">Kennung einer Konfiguration, none = in keiner.</param>
    /// <param name="Exception">with oder without.</param>
    /// <param name="Devices">Kennungen von Geräten, mit Komma getrennt. Für sie zählt, wo ein Paket schon installiert ist.</param>
    public sealed record CatalogFilter(string? Q, string? Within, string? Publisher, string? System, string? Name, string? Package, string? Stand, string? Config, string? Exception, string? Devices);

    private sealed record Found(CatalogQuery Query, List<Guid> Chosen, ILookup<string, InstalledPackage> Here, ILookup<string, string> Used, HashSet<string> Everywhere);

    private async Task<Found> FilterAsync(PackageSource from, CatalogFilter f, CancellationToken ct)
    {
        var chosen = Split(f.Devices).Select(d => Guid.TryParse(d, out var id) ? id : default).Where(d => d != default).Take(PackageRules.MaxDevices).ToList();
        var mine = chosen.Count == 0 ? [] : await VisibleAsync(await userAccess.GetAsync(ct), from, ct, chosen);
        var stands = (await packages.StandsAsync(db, [.. mine.Select(d => d.Id)], ct)).Values.ToList();
        var here = stands.SelectMany(s => s.Packages.Values.Where(p => from.Has(p.Id))).Concat(await ByHandAsync(from, stands, ct)).ToLookup(p => p.Id, StringComparer.OrdinalIgnoreCase);
        var configs = packages.Book.Configs.Where(c => c.Source == from.Key).ToList();
        var used = configs.SelectMany(c => PackageRules.Packages(c).Select(p => (p.Id, c.Name))).ToLookup(x => x.Id, x => x.Name, StringComparer.OrdinalIgnoreCase);
        var excepted = packages.Book.Exceptions.Where(e => e.Source == from.Key).ToList();

        HashSet<string>? only = null;
        HashSet<string> without = [];
        // Je Filter Mengen von Paketen. „Alles außer“ gehört zu Werten wie „nicht installiert“, dafür gibt es keine Liste.
        void Apply(CatalogPick? pick, Func<string, (IEnumerable<string> Ids, bool Except)?> set)
        {
            if (pick is null) return;
            var yes = pick.In.Select(set).OfType<(IEnumerable<string> Ids, bool Except)>().ToList();
            var plain = yes.Where(y => !y.Except).SelectMany(y => y.Ids).ToHashSet();
            if (yes.Exists(y => y.Except)) without.UnionWith(yes.Where(y => y.Except).Select(y => y.Ids).Aggregate((a, b) => a.Intersect(b)).Except(plain));
            else if (yes.Count > 0) only = only is null ? plain : [.. only.Intersect(plain)];
            foreach (var (ids, except) in pick.Out.Select(set).OfType<(IEnumerable<string> Ids, bool Except)>())
                if (!except) without.UnionWith(ids); else only = only is null ? [.. ids] : [.. only.Intersect(ids)];
        }
        Apply(CatalogPick.Parse(f.Stand), s => s switch
        {
            "installed" => (here.Select(g => g.Key), false),
            "update" => (here.Where(g => g.Any(p => p.Available is not null)).Select(g => g.Key), false),
            // Fehlt es auch nur auf einem der Geräte, lässt es sich dort noch installieren.
            "missing" => (here.Where(g => g.Count() >= stands.Count).Select(g => g.Key), true),
            _ => null,
        });
        Apply(CatalogPick.Parse(f.Config), s => s == "none" ? (used.Select(g => g.Key), true) : (configs.Where(c => c.Id.ToString() == s).SelectMany(PackageRules.Packages).Select(p => p.Id), false));
        Apply(CatalogPick.Parse(f.Exception), s => s switch { "with" => (excepted.Select(e => e.PackageId), false), "without" => (excepted.Select(e => e.PackageId), true), _ => null });
        return new(new(f.Q, f.Within ?? "all", CatalogPick.Parse(f.Publisher), CatalogPick.Parse(f.System), CatalogPick.Parse(f.Name), CatalogPick.Parse(f.Package), only, without), chosen, here, used,
            excepted.Where(e => e.CustomerId is null && e.RuleId is null).Select(e => e.PackageId).ToHashSet(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Von Hand installierte Programme, die es auch im Katalog gibt. Die Paketverwaltung nennt sie nicht, sie stehen nur in der Software-Liste.</summary>
    private async Task<List<InstalledPackage>> ByHandAsync(PackageSource from, List<PackageStand> stands, CancellationToken ct)
    {
        // Unter Linux kommt alles aus derselben Paketverwaltung.
        if (from.FromDevices) return [];
        var foreign = stands.ConvertAll(s => s.Foreign().SelectMany(x => x.Names).ToHashSet());
        var names = foreign.SelectMany(n => n).Distinct().ToList();
        if (names.Count == 0) return [];
        var known = await db.PackageCatalog.AsNoTracking().Where(p => from.Managers.Contains(p.Manager) && names.Contains(p.Name.ToLower())).Select(p => new { Id = p.Manager + ":" + p.PackageId, p.Name, p.Versions }).ToListAsync(ct);
        return [.. stands.SelectMany((s, i) => known.Where(p => foreign[i].Contains(p.Name.ToLowerInvariant()) && s.Find(p.Id) is null).Select(p => s.Here(new(p.Id, p.Name), p.Versions.FirstOrDefault()))).OfType<InstalledPackage>()];
    }

    /// <param name="sort">name, id oder publisher, mit einem Minus davor absteigend. Leer = die besten Treffer zuerst.</param>
    public async Task<IActionResult> OnGetCatalogAsync(string? source, string? q, string? within, string? publisher, string? system, string? name, string? package, string? stand, string? config, string? exception, string? devices, string? sort, int? page, int? size, CancellationToken ct)
    {
        if (Of(source) is not { } from) return Answer(false, NoSource);
        var (query, chosen, here, used, everywhere) = await FilterAsync(from, new(q, within, publisher, system, name, package, stand, config, exception, devices), ct);
        var take = Math.Clamp(size ?? 50, 1, 250);
        query = query with { Sort = sort?.TrimStart('-'), Down = sort?.StartsWith('-') == true, Skip = (Math.Clamp(page ?? 1, 1, 1_000_000) - 1) * take, Take = take };
        var state = await StateAsync(from, ct);
        string? problem = null;
        // Flathub, Snap und Quellen aus Erweiterungen haben keinen eigenen Katalog, und ohne Internet am Server ist der von WinGet leer: Dann sucht ein Gerät.
        if (state.Count == 0 && !from.FromDevices && query.Skip == 0 && !string.IsNullOrWhiteSpace(q) && query.Only is null) problem = await catalog.AskDeviceAsync(db, from, q, chosen, ct);
        var (list, total) = await PackageCatalog.SearchAsync(db, from, query, ct);
        return new JsonResult(new
        {
            ok = true, total, state, problem = problem is null ? null : Texts.Say(problem),
            rows = list.Select(p =>
            {
                var id = $"{p.Manager}:{p.PackageId}";
                var there = here[id].ToList();
                return new CatalogRow(id, p.PackageId, p.Name, p.Publisher, p.Description, p.Versions, p.Systems, p.Origin, there.Count, there.Count(x => x.Available is not null), everywhere.Contains(id), [.. used[id].Distinct()], p is { Manager: "snap", Moniker: "classic" });
            }),
        });
    }

    /// <summary>Werte einer Spalte für den Filter im Kopf, mit den übrigen Filtern: die häufigsten 500.</summary>
    /// <param name="col">name, package, publisher oder system.</param>
    public async Task<IActionResult> OnGetValuesAsync(string? source, string? col, string? q, string? within, string? publisher, string? system, string? name, string? package, string? stand, string? config, string? exception, string? devices, CancellationToken ct)
    {
        if (Of(source) is not { } from) return Answer(false, NoSource);
        var query = (await FilterAsync(from, new(q, within, col == "publisher" ? null : publisher, col == "system" ? null : system, col == "name" ? null : name, col == "package" ? null : package, stand, config, exception, devices), ct)).Query;
        var all = PackageCatalog.Find(db, from, query);
        var values = col switch { "name" => all.Select(p => p.Name), "package" => all.Select(p => p.PackageId), "publisher" => all.Where(p => p.Publisher != "").Select(p => p.Publisher), "system" => all.SelectMany(p => p.Systems), _ => null };
        if (values is null) return BadRequest();
        var list = await values.GroupBy(v => v).Select(g => new { g.Key, Count = g.Count() }).OrderByDescending(g => g.Count).ThenBy(g => g.Key).Take(MaxPublishers).ToListAsync(ct);
        return new JsonResult(list.Select(v => new object[] { new Raw(v.Key), v.Count }));
    }

    /// <summary>Wie frisch der Katalog ist.</summary>
    /// <param name="Count">0 = es gibt keinen Katalog, gesucht wird direkt über ein Gerät.</param>
    public sealed record CatalogState(int Count, long? Fetched, string? Error, [property: AsIs] string? Busy, [property: AsIs] IReadOnlyList<string> Systems);

    private async Task<CatalogState> StateAsync(PackageSource source, CancellationToken ct)
    {
        var managers = source.Managers.ToArray();
        var feeds = await db.PackageFeeds.AsNoTracking().Where(f => managers.Contains(f.Manager)).Select(f => new { f.Count, f.FetchedUtc, f.Error, f.Systems }).ToListAsync(ct);
        return new(feeds.Sum(f => f.Count), feeds.Max(f => f.FetchedUtc) is { } at ? Ms(at) : null, feeds.Select(f => f.Error).FirstOrDefault(e => e is not null), catalog.Loading(source.Key) ? catalog.Busy ?? source.Label : catalog.Waiting(source.Key) ? source.Label : null, [.. feeds.SelectMany(f => f.Systems).Distinct().Order(StringComparer.CurrentCultureIgnoreCase)]);
    }

    /// <summary>Auswahl für die Filter: die Hersteller mit den meisten Paketen, Systeme und Konfigurationen.</summary>
    public async Task<IActionResult> OnGetChoicesAsync(string? source, CancellationToken ct)
    {
        if (Of(source) is not { } from) return Answer(false, NoSource);
        var managers = from.Managers.ToArray();
        var publishers = await db.PackageCatalog.AsNoTracking().Where(p => managers.Contains(p.Manager) && p.Publisher != "").GroupBy(p => p.Publisher).OrderByDescending(g => g.Count()).Take(MaxPublishers).Select(g => g.Key).ToListAsync(ct);
        return new JsonResult(new
        {
            ok = true, publishers = publishers.Order(StringComparer.CurrentCultureIgnoreCase).Select(p => new Raw(p)), systems = (await StateAsync(from, ct)).Systems.Select(s => new Raw(s)),
            configs = packages.Book.Configs.Where(c => c.Source == from.Key).Select(c => new { c.Id, name = new Raw(c.Name) }),
        });
    }

    /// <summary>Alle Versionen eines Pakets, die neueste zuerst.</summary>
    /// <param name="package">Kennung wie „winget:Mozilla.Firefox“.</param>
    public async Task<IActionResult> OnGetVersionsAsync(string? package, CancellationToken ct)
        => !PackageRules.ValidId(package) || PackageRules.SourceOf(extensions, package) is not { } from ? Answer(false, "Dieses Paket gibt es nicht.")
            : from.Own ? new JsonResult(new { ok = true, versions = Seen(await userAccess.GetAsync(ct)).Find(i => i.Key.Equals(package, StringComparison.OrdinalIgnoreCase))?.Versions.Where(v => v.Released).Select(v => new Raw(v.Version)) ?? [] }) : new JsonResult(new { ok = true, versions = (await catalog.VersionsAsync(db, from, package!, ct)).Select(v => new Raw(v)) });

    /// <summary>Holt den Katalog neu, ohne den nächsten Abruf abzuwarten.</summary>
    public async Task<IActionResult> OnPostRefreshAsync(string? source, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PatchingManageRefresh, ct)) return Denied(Permissions.PatchingManageRefresh);
        if (Of(source) is not { } from) return Answer(false, NoSource);
        if (!CatalogPlan.Has(from.Key)) return Answer(false, "Diese Quelle hat keinen Katalog, dort sucht Bastion direkt über ein Gerät.");
        if (catalog.Request([from.Key], User.Identity?.Name ?? "unbekannt").Count == 0) return Answer(false, "Der Katalog wird gerade schon aktualisiert.");
        await audit.WriteAsync("package.catalog.refresh", from.Label, "", ct);
        return Answer(true, "Der Katalog wird aktualisiert. Das dauert meist weniger als eine Minute.");
    }

    /// <summary>Fragt Geräte jetzt, was installiert ist. Die Antwort ersetzt den gespeicherten Stand.</summary>
    /// <param name="devices">Kennungen der Geräte, mit Komma getrennt.</param>
    public async Task<IActionResult> OnPostLiveAsync(string? source, string? devices, CancellationToken ct)
    {
        if (Of(source) is not { } from) return Answer(false, NoSource);
        var ids = Split(devices).Select(d => Guid.TryParse(d, out var id) ? id : default).Where(d => d != default).ToList();
        if (ids.Count == 0) return Answer(false, "Bitte mindestens ein Gerät auswählen.");
        if (ids.Count > PackageRules.MaxDevices) return Answer(false, $"Auf einmal gehen höchstens {PackageRules.MaxDevices} Geräte.");
        var all = await VisibleAsync(await userAccess.GetAsync(ct), from, ct, ids);
        if (all.Count == 0) return Answer(false, "Diese Geräte gibt es nicht mehr.");
        var online = all.Where(d => tracker.IsConnected(d.Id)).Select(d => d.Id).ToList();
        var (answered, offline) = (await packages.LiveAsync(online, ct), all.Count - online.Count);
        List<string> said = [];
        if (answered > 0) said.Add(answered == 1 ? "1 Gerät hat geantwortet, sein Stand ist jetzt aktuell." : $"{answered} Geräte haben geantwortet, ihr Stand ist jetzt aktuell.");
        if (online.Count - answered is > 0 and var silent) said.Add(silent == 1 ? "1 Gerät hat nicht geantwortet, dort gilt der letzte Stand." : $"{silent} Geräte haben nicht geantwortet, dort gilt der letzte Stand.");
        if (offline > 0) said.Add(offline == 1 ? "1 Gerät ist offline, dort gilt der letzte Stand." : $"{offline} Geräte sind offline, dort gilt der letzte Stand.");
        return new JsonResult(new { ok = answered > 0, message = string.Join(" ", said.Select(s => Texts.Say(s))) });
    }

    // ---------- Direkt installieren ----------

    /// <param name="package">Kennung wie „winget:Mozilla.Firefox“.</param>
    /// <param name="name">Name für Anzeige und Protokoll.</param>
    /// <param name="devices">Kennungen der Geräte, mit Komma getrennt.</param>
    /// <param name="version">Leer = die neueste.</param>
    /// <param name="runAs">system oder user = angemeldeter Benutzer mit erhöhten Rechten.</param>
    /// <param name="parameters">Weitere Parameter für das Installationsprogramm. Sie brauchen zusätzlich das Recht für die Remote-Shell.</param>
    public async Task<IActionResult> OnPostInstallAsync(string? package, string? name, string? devices, string? version, string? runAs, string? parameters, CancellationToken ct)
    {
        if (SoftwareSets.Of(package) is { } set) return await InstallSetAsync(set, devices, ct);
        if (!PackageRules.ValidId(package) || PackageRules.SourceOf(extensions, package) is not { } from) return Answer(false, "Dieses Paket gibt es nicht.");
        var wanted = PackageRules.Clean(new(package!, name ?? "", version, parameters));
        if (wanted.Name.Length > 300) return Answer(false, "Der Name eines Pakets ist zu lang.");
        if (wanted.Version is not null && !PackageRules.ValidVersion(wanted.Version)) return Answer(false, "Diese Version gibt es nicht.");
        if (wanted.Version is not null && from.Latest) return Answer(false, PackageRules.OnlyLatest(from));
        if (PackageRules.ParameterProblem(wanted.Parameters, from) is { } problem) return Answer(false, problem);
        runAs ??= PackageRules.System;
        if (runAs is not (PackageRules.System or PackageRules.User) || runAs == PackageRules.User && !from.AsUser) return Answer(false, "Dieses Konto gibt es hier nicht.");
        var ids = Split(devices).Select(d => Guid.TryParse(d, out var id) ? id : default).Where(d => d != default).ToList();
        if (ids.Count == 0) return Answer(false, "Bitte mindestens ein Gerät auswählen.");
        if (ids.Count > PackageRules.MaxDevices) return Answer(false, $"Auf einmal gehen höchstens {PackageRules.MaxDevices} Geräte.");
        var access = await userAccess.GetAsync(ct);
        var all = await VisibleAsync(access, from, ct, ids);
        if (all.Exists(d => !access.Has(Permissions.SoftwareInstallNew, d.Customer))) return Denied(Permissions.SoftwareInstallNew);
        if (wanted.Parameters is not null && all.Exists(d => !access.Has(Permissions.RemoteShell, d.Customer))) return Denied(Permissions.RemoteShell);
        var blocked = all.Where(d => packages.Book.Excepted(d).Contains(wanted.Id)).ToList();
        var left = all.Except(blocked).ToList();
        // Ein eigenes Paket kann nur für einen Kunden gelten oder noch ohne Freigabe sein.
        List<string> unfit = [];
        if (from.Own)
        {
            var stands = await packages.StandsAsync(db, [.. left.Select(d => d.Id)], ct);
            unfit = [.. left.Select(d => stands[d.Id].Own.Problem(wanted)).OfType<string>()];
            left.RemoveAll(d => stands[d.Id].Own.Problem(wanted) is not null);
        }
        if (left.Count == 0) return Answer(false, all.Count == 0 ? "Diese Geräte gibt es nicht mehr." : unfit.Count > 0 ? PackageRules.Label(PackageRules.Skips, unfit[0]) + "." : PackageGuard.Refusal);
        var (jobs, already) = await packages.QueueAsync(db, [.. left.Select(d => d.Id)], wanted, PackageRules.Install, from.Key, runAs, By, ct);
        await audit.WriteAsync("package.install", wanted.Name, $"{wanted.Id}, {(wanted.Version is null ? "neueste Version" : $"Version {wanted.Version}")}, {(jobs.Count == 1 ? "1 Gerät" : $"{jobs.Count} Geräte")}{(runAs == PackageRules.User ? ", als angemeldeter Benutzer" : "")}{(wanted.Parameters is null ? "" : ", mit weiteren Parametern")}", ct);
        _ = Task.Run(() => packages.RunAsync(CancellationToken.None), CancellationToken.None);
        var offline = jobs.Count(j => !tracker.IsConnected(j.AgentId));
        List<string> said = [jobs.Count == 1 ? "Installation auf 1 Gerät eingereiht." : $"Installation auf {jobs.Count} Geräten eingereiht."];
        if (offline > 0) said.Add(offline == 1 ? "1 Gerät ist offline und kommt dran, sobald es wieder da ist." : $"{offline} Geräte sind offline und kommen dran, sobald sie wieder da sind.");
        if (already > 0) said.Add(already == 1 ? "Auf 1 Gerät steht dasselbe Paket schon an." : $"Auf {already} Geräten steht dasselbe Paket schon an.");
        if (blocked.Count > 0) said.Add(blocked.Count == 1 ? "1 Gerät bleibt wegen einer Ausnahme außen vor." : $"{blocked.Count} Geräte bleiben wegen einer Ausnahme außen vor.");
        if (unfit.Count > 0) said.Add($"{(unfit.Count == 1 ? "1 Gerät bleibt" : $"{unfit.Count} Geräte bleiben")} außen vor: {PackageRules.Label(PackageRules.Skips, unfit[0])}.");
        return new JsonResult(new { ok = jobs.Count > 0, message = string.Join(" ", said.Select(s => Texts.Say(s))) });
    }

    /// <summary>Ein Softwarepaket: Jedes Gerät bekommt daraus, was es für sein System gibt und was dort noch fehlt.</summary>
    private async Task<IActionResult> InstallSetAsync(Guid id, string? devices, CancellationToken ct)
    {
        if (packages.Book.Sets.FirstOrDefault(s => s.Id == id) is not { } set) return Answer(false, "Dieses Softwarepaket gibt es nicht mehr.");
        var ids = Split(devices).Select(d => Guid.TryParse(d, out var g) ? g : default).Where(d => d != default).ToList();
        if (ids.Count == 0) return Answer(false, "Bitte mindestens ein Gerät auswählen.");
        if (ids.Count > PackageRules.MaxDevices) return Answer(false, $"Auf einmal gehen höchstens {PackageRules.MaxDevices} Geräte.");
        var access = await userAccess.GetAsync(ct);
        var all = await packages.DevicesAsync(db, UserAccess.FilterDevices(db.Agents.Where(a => ids.Contains(a.Id)), access, Permissions.UpdatesView), ct);
        if (all.Count == 0) return Answer(false, "Diese Geräte gibt es nicht mehr.");
        if (all.Exists(d => !access.Has(Permissions.SoftwareInstallNew, d.Customer))) return Denied(Permissions.SoftwareInstallNew);
        var stands = await packages.StandsAsync(db, [.. all.Select(d => d.Id)], ct);
        var (queued, reached) = (0, 0);
        foreach (var d in all)
        {
            var (stand, excepted, before) = (stands[d.Id], packages.Book.Excepted(d), queued);
            foreach (var (wanted, source) in packages.Unfold(new(SoftwareSets.IdOf(id), set.Name), d.Platform, stand) ?? [])
                if (!excepted.Contains(wanted.Id) && stand.Find(wanted) is null && stand.Elsewhere(wanted) is null && !(source.Own && stand.Own.Problem(wanted) is not null))
                    queued += (await packages.QueueAsync(db, [d.Id], wanted, PackageRules.Install, source.Key, PackageRules.System, By, ct)).Jobs.Count;
            if (queued > before) reached++;
        }
        await audit.WriteAsync("package.install", set.Name, $"Softwarepaket, {(queued == 1 ? "1 Programm" : $"{queued} Programme")} auf {(reached == 1 ? "1 Gerät" : $"{reached} Geräten")}", ct);
        _ = Task.Run(() => packages.RunAsync(CancellationToken.None), CancellationToken.None);
        return Answer(true, queued == 0 ? "Schon installiert, nichts zu tun." : $"{(queued == 1 ? "1 Programm" : $"{queued} Programme")} auf {(reached == 1 ? "1 Gerät" : $"{reached} Geräten")} eingereiht.");
    }

    // ---------- History ----------

    /// <param name="Kind">config, manual oder kiosk.</param>
    /// <param name="Text">Was geschah oder warum nicht, in Worten.</param>
    /// <param name="Error">Kennung für Ursache und Protokoll.</param>
    public sealed record HistoryRow(Guid Id, Guid Agent, [property: AsIs] string Device, string Type, [property: AsIs] string? Customer, Guid? CustomerId, [property: AsIs] IReadOnlyList<string> CustomerTags, bool Online, Guid? Config, [property: AsIs] string By, string Kind, string? Occasion, [property: AsIs] string Package, [property: AsIs] string Bare, [property: AsIs] string Name,
        [property: AsIs] string? From, [property: AsIs] string? Version, string Action, string ActionText, string State, string StateText, string? Text, string? Advice, string? Code, string RunAsText, bool Custom, long At, long Created, long? Started, [property: AsIs] string? Error, bool Again, bool CanInstall, bool Logs);

    private (DateTimeOffset From, DateTimeOffset To) Span(DateTime? from, DateTime? to)
    {
        var now = time.GetUtcNow();
        var start = from is { } f ? ScheduleZones.ToUtc(f.Date, TimeZoneInfo.Local) : now.AddDays(-30);
        return (start < now.AddDays(-MaxHistoryDays) ? now.AddDays(-MaxHistoryDays) : start, to is { } t ? ScheduleZones.ToUtc(t.Date.AddDays(1), TimeZoneInfo.Local) : now.AddDays(1));
    }

    private async Task<(List<HistoryRow> Rows, bool More, int Skipped)> HistoryAsync(PackageSource source, DateTimeOffset from, DateTimeOffset to, bool skipped, Guid? device, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var devices = (await VisibleAsync(access, source, ct, device is { } one ? [one] : null)).ToDictionary(d => d.Id);
        var ids = devices.Keys.ToList();
        var all = db.PackageJobs.AsNoTracking().Where(j => j.Source == source.Key && ids.Contains(j.AgentId) && j.AtUtc >= from && j.AtUtc <= to);
        // Was noch wartet, gehört immer dazu, auch wenn es vor dem Zeitraum angelegt wurde.
        var jobs = await all.Where(j => skipped || j.State != PackageJobEntity.Skipped).OrderByDescending(j => j.AtUtc).ThenByDescending(j => j.Id).Take(MaxHistory + 1).ToListAsync(ct);
        var left = await all.CountAsync(j => j.State == PackageJobEntity.Skipped, ct);
        var logs = access.HasAny(Permissions.SoftwareView);
        var tags = await db.Customers.AsNoTracking().Select(c => new { c.Id, c.Tags }).ToDictionaryAsync(c => c.Id, c => c.Tags, ct);
        return ([.. jobs.Take(MaxHistory).Select(j =>
        {
            var d = devices[j.AgentId];
            var cause = j.State is PackageJobEntity.Failed or PackageJobEntity.Blocked ? InstallCauses.For(j.Cause, j.Code, j.Message, j.Code is not null || j.StartedUtc is not null) : null;
            var text = j.State switch
            {
                PackageJobEntity.Skipped => PackageRules.Label(PackageRules.Skips, j.Reason) + (j.Reason == PackageRules.Elsewhere && j.Message is { } other ? $" („{other}“)" : ""),
                PackageJobEntity.Failed => cause is { Key: InstallCauses.Unknown } ? j.Message ?? cause.Text : cause?.Text ?? j.Message,
                PackageJobEntity.Reboot => "Fertig nach einem Neustart des Geräts",
                PackageJobEntity.Running => null,
                PackageJobEntity.Ok => j.Message ?? (j.Action == PackageRules.Upgrade && j.FromVersion is { } old ? $"Von {old} aktualisiert" : null),
                _ => j.Message,
            };
            var kind = j.Occasion == PackageRules.Kiosk ? "kiosk" : j.ConfigId is null ? "manual" : "config";
            return new HistoryRow(j.Id, j.AgentId, d.Name, d.Type, d.Customer is null ? null : d.CustomerName, d.Customer, d.Customer is { } of && tags.TryGetValue(of, out var own) ? own : [], tracker.IsConnected(d.Id), j.ConfigId, j.By, kind, PackageRules.Occasions.FirstOrDefault(o => o.Key == j.Occasion).Label, j.PackageId, PackageRules.Bare(j.PackageId), j.Name, j.FromVersion, j.Version,
                j.Action, PackageRules.Label(PackageRules.Actions, j.Action), j.State, PackageRules.Label(PackageRules.States, j.State), text, cause?.Advice, j.Code is { } code && j.State != PackageJobEntity.Ok ? InstallCauses.Show(code) + (j.Inner is { } inner ? $" / {InstallCauses.Show(inner)}" : "") : null,
                j.RunAs == PackageRules.User ? "Angemeldeter Benutzer (mit erhöhten Rechten)" : source.Windows ? "System (Dienstkonto)" : "root", j.Custom, Ms(j.AtUtc), Ms(j.CreatedUtc), j.StartedUtc is { } s ? Ms(s) : null, j.JobId,
                // Parameter hebt Bastion nicht auf, ohne sie wäre es nicht mehr dasselbe.
                j.State is PackageJobEntity.Failed or PackageJobEntity.Undelivered or PackageJobEntity.Blocked && (!j.Custom || source.Own && j.ConfigId is not null), access.Has(j.Action == PackageRules.Uninstall ? Permissions.SoftwareUninstall : Permissions.SoftwareInstallRepair, d.Customer), logs && j.State == PackageJobEntity.Failed && j.JobId is not null);
        })], jobs.Count > MaxHistory, left);
    }

    /// <summary>Was Bastion installiert, aktualisiert, deinstalliert oder übersprungen hat.</summary>
    /// <param name="from">Erster Tag, leer = die letzten 30 Tage.</param>
    /// <param name="to">Letzter Tag, leer = heute.</param>
    /// <param name="skipped">true = auch Pakete, bei denen es nichts zu tun gab, samt Grund.</param>
    /// <param name="device">Nur dieses Gerät.</param>
    public async Task<IActionResult> OnGetHistoryAsync(string? source, DateTime? from, DateTime? to, bool? skipped, Guid? device, CancellationToken ct)
    {
        if (Of(source) is not { } of) return Answer(false, NoSource);
        var (start, end) = Span(from, to);
        var (rows, more, left) = await HistoryAsync(of, start, end, skipped == true, device, ct);
        return new JsonResult(new { ok = true, rows, more, max = MaxHistory, skipped = left });
    }

    /// <summary>Versucht einen gescheiterten Auftrag sofort noch einmal.</summary>
    public async Task<IActionResult> OnPostAgainAsync(Guid job, CancellationToken ct)
    {
        if (await db.PackageJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == job, ct) is not { } old || Of(old.Source) is not { } from) return Answer(false, "Diesen Auftrag gibt es nicht mehr.");
        var access = await userAccess.GetAsync(ct);
        if ((await VisibleAsync(access, from, ct, [old.AgentId])).FirstOrDefault() is not { } device) return NotFound();
        var uninstall = old.Action == PackageRules.Uninstall;
        if (!access.Has(uninstall ? Permissions.SoftwareUninstall : Permissions.SoftwareInstallRepair, device.Customer)) return Denied(uninstall ? Permissions.SoftwareUninstall : Permissions.SoftwareInstallRepair);
        // Bei eigenen Paketen stehen die Parameter in der Konfiguration, von dort kommen sie wieder.
        var kept = old.Custom && from.Own && packages.Book.Configs.FirstOrDefault(c => c.Id == old.ConfigId) is { } config ? PackageRules.Packages(config).Find(p => p.Id.Equals(old.PackageId, StringComparison.OrdinalIgnoreCase))?.Parameters : null;
        if (old.Custom && kept is null) return Answer(false, "Dabei waren weitere Parameter angegeben, die hebt Bastion nicht auf. Bitte im Katalog neu starten oder auf den nächsten Termin warten.");
        if (!uninstall && packages.Book.Excepted(device).Contains(old.PackageId)) return Answer(false, PackageGuard.Refusal);
        ConfigPackage wanted = new(old.PackageId, old.Name, old.Pinned ? old.Version : null, kept);
        if (from.Own && !uninstall && (await packages.StandsAsync(db, [old.AgentId], ct))[old.AgentId].Own.Problem(wanted) is { } unfit && !(unfit == PackageRules.Unreleased && old.Occasion == PackageRules.Test)) return Answer(false, PackageRules.Label(PackageRules.Skips, unfit) + ".");
        var (jobs, already) = await packages.QueueAsync(db, [old.AgentId], wanted, old.Action, old.Source, old.RunAs, By, ct, old.Occasion == PackageRules.Test ? PackageRules.Test : PackageRules.Manual);
        if (already > 0) return Answer(false, "Dasselbe Paket steht auf diesem Gerät schon an.");
        await audit.WriteAsync("package.install", old.Name, $"{old.PackageId} auf {device.Name}, noch einmal", ct);
        _ = Task.Run(() => packages.RunAsync(CancellationToken.None), CancellationToken.None);
        return Answer(true, tracker.IsConnected(old.AgentId) ? "Der nächste Versuch läuft." : "Das Gerät ist offline. Es geht los, sobald es wieder da ist.", jobs[0].Id);
    }

    /// <summary>Nimmt einen Auftrag zurück, der noch nicht am Gerät ist.</summary>
    public async Task<IActionResult> OnPostCancelAsync(Guid job, CancellationToken ct)
    {
        if (await db.PackageJobs.FirstOrDefaultAsync(j => j.Id == job && j.State == PackageJobEntity.Waiting, ct) is not { } j || Of(j.Source) is not { } from) return Answer(false, "Der Auftrag ist schon am Gerät oder fertig.");
        var access = await userAccess.GetAsync(ct);
        if ((await VisibleAsync(access, from, ct, [j.AgentId])).FirstOrDefault() is not { } device) return NotFound();
        if (!access.Has(Permissions.SoftwareInstallNew, device.Customer)) return Denied(Permissions.SoftwareInstallNew);
        (j.State, j.Message, j.Parameters, j.AtUtc) = (PackageJobEntity.Undelivered, $"Abgesagt von {By}.", null, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("package.cancel", j.Name, $"{j.PackageId} auf {device.Name}", ct);
        return Answer(true, "Auftrag abgesagt.");
    }

    // ---------- Export ----------

    public async Task<IActionResult> OnGetExportAsync(string? source, DateTime? from, DateTime? to, bool? skipped, CancellationToken ct)
    {
        if (Of(source) is not { } of) return NotFound();
        var csv = new StringBuilder("\ufeff");
        void Line(params string?[] cells) => csv.AppendJoin(';', cells.Select(AuditPage.Csv)).Append("\r\n");
        Line("Zeitpunkt", "Kunde", "Geräteklasse", "Gerät", "Konfiguration", "Paket", "Paket-ID", "Vorher", "Version", "Aktion", "Status", "Details", "Code", "Anlass");
        var (start, end) = Span(from, to);
        foreach (var r in (await HistoryAsync(of, start, end, skipped == true, null, ct)).Rows)
            Line(DateTimeOffset.FromUnixTimeMilliseconds(r.At).ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture), r.Customer, r.Type, r.Device, r.By, r.Name, r.Bare, r.From, r.Version, r.ActionText, r.StateText, r.Text, r.Code, r.Occasion);
        return File(Encoding.UTF8.GetBytes(csv.ToString()), "text/csv; charset=utf-8", $"{of.Key}-history-{DateTime.Now:yyyy-MM-dd}.csv");
    }
}
