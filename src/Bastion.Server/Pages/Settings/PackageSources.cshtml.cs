using System.Text.Json;
using Bastion.Extensions;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Eigene Paketquellen für Chocolatey (ab 0.68.6). Ohne Quelle ist Chocolatey aus.</summary>
[RequirePermission(Permissions.AgentsReleaseSourcesView, global: true, Change = Permissions.AgentsReleaseSources)]
[HandlerPermission(Permissions.AgentsReleaseSourcesTest, "Test")]
[HandlerPermission(Permissions.AgentsReleaseSourcesView, "Setup")]
public sealed class PackageSourcesModel(BastionDbContext db, PackageRepositories repositories, AgentConnectionTracker tracker, AgentActionService actions, UserAccess userAccess, AuditLog audit) : PageModel
{
    public sealed record DeviceRow(Guid Id, string Name, string? Customer, string Repositories, string? Version, string Style, string State, string? Hint, bool Online, bool Missing);

    public IReadOnlyList<PackageRepository> All => repositories.All;
    public string AddressOf(PackageRepository r) => repositories.AddressOf(r);
    public IReadOnlyList<DeviceRow> Devices { get; private set; } = [];
    public IReadOnlyList<(Guid Id, string Name)> Rules { get; private set; } = [];
    /// <summary>Geräte, von denen aus sich eine Quelle testen lässt.</summary>
    public IReadOnlyList<DeviceRow> Testers { get; private set; } = [];
    public bool CanSetup { get; private set; }
    [TempData] public string? Message { get; set; }
    [TempData] public bool MessageBad { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        CanSetup = (await userAccess.GetAsync(ct)).HasGlobal(Permissions.SoftwareInstallManager);
        Rules = (await Bastion.Server.Assignments.AssignmentTargets.LoadAsync(db, ct)).Where(r => r.Type is "packages" or "all").Select(r => (r.Id, r.Name)).ToList();
        var agents = await db.Agents.AsNoTracking().Where(a => a.OsPlatform == "windows" && a.RemovalRequestedUtc == null).OrderBy(a => a.Hostname)
            .Select(a => new { a.Id, a.Hostname, Customer = a.Site == null ? null : a.Site.Customer!.Name, a.AgentVersion, a.HealthJson }).ToListAsync(ct);
        var valid = await repositories.ForAsync(db, db.Agents, ct);
        var waiting = (await db.PackageTakeovers.AsNoTracking().Where(t => t.Package == "" && t.Source == PackageRepositories.Choco).ToListAsync(ct)).GroupBy(t => t.AgentId).ToDictionary(g => g.Key, g => g.MaxBy(t => t.CreatedUtc)!);
        var rows = agents.Select(a => Row(a.Id, a.Hostname, a.Customer, a.AgentVersion, tracker.IsConnected(a.Id), valid.GetValueOrDefault(a.Id), HealthStore.Parse(a.HealthJson), waiting.GetValueOrDefault(a.Id))).ToList();
        Testers = rows.Where(r => r.Online && valid.ContainsKey(r.Id)).ToList();
        Devices = repositories.Enabled ? rows : [];
    }

    internal static DeviceRow Row(Guid id, string name, string? customer, string? agent, bool online, PackageSetupDto? setup, AgentHealthDto? health, PackageTakeoverEntity? job)
    {
        if (setup is null) return new DeviceRow(id, name, customer, "—", null, "warn", "Agent zu alt", $"Braucht Agent {AgentFeatures.PackageRepositoriesMinVersion}, installiert ist {agent}.", online, false);
        if (setup.Chocolatey.Count == 0) return new DeviceRow(id, name, customer, "Keine", null, "outline", "Aus", "Für dieses Gerät gilt keine Paketquelle.", online, false);
        var names = string.Join(", ", setup.Chocolatey.Select(r => r.Name));
        var tool = health?.PackageTool;
        var newer = health?.AppUpdateList?.FirstOrDefault(a => a.Source == PackageRepositories.Choco && a.Id.Equals("chocolatey", StringComparison.OrdinalIgnoreCase))?.Available;
        var hint = tool is { SelfUpdatedUtc: { } at, SelfUpdatedFrom: { } from } ? $"{at.ToLocalTime():dd.MM.yyyy HH:mm} automatisch von {from} aktualisiert" : null;
        if (tool is null) return new DeviceRow(id, name, customer, names, null, "outline", online ? "Wird übertragen" : "Offline", online ? null : "Folgt beim nächsten Verbinden.", online, false);
        if (tool.Error is { } error) return new DeviceRow(id, name, customer, names, tool.Version, "bad", "Fehler", error, online, tool.Version is null);
        if (tool.Version is null)
            return job switch
            {
                { Status: PackageTakeoverEntity.Waiting } => new DeviceRow(id, name, customer, names, null, "info", "Einrichtung wartet", online ? job.Message : "Folgt, sobald das Gerät online ist.", online, false),
                { Status: PackageTakeoverEntity.Running } => new DeviceRow(id, name, customer, names, null, "info", "Wird eingerichtet", null, online, false),
                { Status: PackageTakeoverEntity.Failed } => new DeviceRow(id, name, customer, names, null, "bad", "Einrichtung fehlgeschlagen", job.Message, online, true),
                _ => new DeviceRow(id, name, customer, names, null, "outline", "Nicht eingerichtet", null, online, true),
            };
        return new DeviceRow(id, name, customer, names, tool.Version, newer is null ? "ok" : "warn", newer is null ? "Eingerichtet" : $"{newer} steht an", hint, online, false);
    }

    /// <param name="source">Kennung der Quelle, die geändert wird; leer = eine neue.</param>
    public async Task<IActionResult> OnPostSaveAsync(string? source, string? name, string? address, string? user, string? password, bool removePassword, string? scope, Guid[]? rules, CancellationToken ct)
    {
        var old = string.IsNullOrEmpty(source) ? null : repositories.Find(source);
        if (!string.IsNullOrEmpty(source) && old is null) return Back("Diese Paketquelle gibt es nicht mehr.", bad: true);
        PackageRepository entry;
        if (scope == "rules" && rules is not { Length: > 0 }) return Back("Nicht gespeichert: Bitte mindestens eine Zuweisung auswählen oder die Quelle für alle Geräte gelten lassen.", bad: true);
        IReadOnlyList<Guid>? valid = scope == "rules" ? (await Bastion.Server.Assignments.AssignmentTargets.LoadAsync(db, ct)).Select(r => r.Id).Where(rules!.Contains).Take(50).ToList() : null;
        if (old?.Extension is not null) entry = old with { Rules = valid };
        else
        {
            (name, address, user) = (name?.Trim() ?? "", address?.Trim() ?? "", user?.Trim() ?? "");
            if (name.Length is 0 or > 40 || name.Any(char.IsControl)) return Back("Nicht gespeichert: Bitte einen Namen mit höchstens 40 Zeichen eingeben.", bad: true);
            if (All.Any(r => r.Id != old?.Id && r.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase))) return Back($"Nicht gespeichert: Eine Paketquelle mit dem Namen „{name}“ gibt es schon.", bad: true);
            if (PackageAddress.Problem(address) is { } problem) return Back($"Nicht gespeichert: {problem}", bad: true);
            if (user.Length > 100 || (password?.Length ?? 0) > 200 || $"{user}{password}".Any(char.IsControl)) return Back("Nicht gespeichert: Benutzer oder Kennwort ist zu lang oder enthält unerlaubte Zeichen.", bad: true);
            if (PackageAddress.IsFolder(address) && (user.Length > 0 || !string.IsNullOrEmpty(password))) return Back("Nicht gespeichert: Bei einem Ordner gehen Benutzer und Kennwort nicht. Der Agent greift dort mit dem Konto des Computers zu.", bad: true);
            // Das Kennwort gilt nur für den Server, für den es eingegeben wurde.
            var keep = !removePassword && old?.HasPassword == true && string.IsNullOrEmpty(password) && user.Length > 0 && SameServer(old.Address!, address);
            if (!string.IsNullOrEmpty(password) && user.Length == 0) return Back("Nicht gespeichert: Zum Kennwort fehlt der Benutzer.", bad: true);
            entry = new PackageRepository(old?.Id ?? PackageRepositories.NewId(), name, address, user.Length == 0 ? null : user, keep ? old!.Password : string.IsNullOrEmpty(password) ? null : repositories.Protect(password), null, old?.Enabled ?? true, old?.Order ?? 0, valid);
        }
        try { await repositories.SaveAsync(db, entry, ct); }
        catch (ExtensionException ex) { return Back($"Nicht gespeichert: {ex.Message}", bad: true); }
        await audit.WriteAsync(old is null ? "packages.add" : "packages.change", entry.Name, $"{AddressOf(entry)}, {(entry.User is null ? "ohne Anmeldung" : "mit Anmeldung")}, {(entry.Rules is null ? "alle Geräte" : $"{entry.Rules.Count} {(entry.Rules.Count == 1 ? "Zuweisung" : "Zuweisungen")}")}", ct);
        var lost = old?.HasPassword == true && !entry.HasPassword && !removePassword && entry.User is not null;
        return Back($"„{entry.Name}“ gespeichert. Verbundene Geräte übernehmen das jetzt, alle anderen beim nächsten Verbinden." + (lost ? " Das bisherige Kennwort galt für einen anderen Server und ist gelöscht, bitte neu eintragen." : ""), bad: lost);
    }

    internal static bool SameServer(string a, string b) => Uri.TryCreate(a, UriKind.Absolute, out var x) && Uri.TryCreate(b, UriKind.Absolute, out var y)
        && Uri.Compare(x, y, UriComponents.SchemeAndServer, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0;

    public async Task<IActionResult> OnPostSwitchAsync(string? source, bool on, CancellationToken ct)
    {
        if (repositories.Find(source) is not { } r) return Back("Diese Paketquelle gibt es nicht mehr.", bad: true);
        await repositories.SaveAsync(db, r with { Enabled = on }, ct);
        await audit.WriteAsync(on ? "packages.on" : "packages.off", r.Name, "", ct);
        return Back($"„{r.Name}“ ist {(on ? "eingeschaltet" : "ausgeschaltet")}." + (repositories.Enabled ? "" : " Damit ist Chocolatey aus. Was darüber installiert wurde, bleibt auf den Geräten."));
    }

    public async Task<IActionResult> OnPostMoveAsync(string? source, bool up, CancellationToken ct)
    {
        if (repositories.Find(source) is not { } r) return Back("Diese Paketquelle gibt es nicht mehr.", bad: true);
        await repositories.MoveAsync(db, r.Id, up ? -1 : 1, ct);
        await audit.WriteAsync("packages.order", r.Name, string.Join(", ", All.Select(x => x.Name)), ct);
        return Back("Reihenfolge gespeichert.");
    }

    public async Task<IActionResult> OnPostRemoveAsync(string? source, CancellationToken ct)
    {
        if (await repositories.RemoveAsync(db, source ?? "", ct) is not { } removed) return Back("Diese Paketquelle gibt es nicht mehr.", bad: true);
        await audit.WriteAsync("packages.remove", removed.Name, removed.Address ?? "", ct);
        return Back($"„{removed.Name}“ ist entfernt, auch auf den Geräten. Installierte Programme bleiben.");
    }

    /// <summary>Lässt ein Gerät die Quelle abfragen, denn der Server erreicht sie womöglich gar nicht. Die Zugangsdaten stehen in keinem Protokoll.</summary>
    public async Task<IActionResult> OnPostTestAsync(string? source, Guid device, CancellationToken ct)
    {
        if (repositories.Find(source) is not { } r || repositories.Describe(r) is not { } described) return new JsonResult(new { ok = false, message = "Die Paketquelle fehlt oder ihr Kennwort ist nicht mehr lesbar. Bitte neu eintragen." });
        if (await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == device && a.OsPlatform == "windows", ct) is not { } agent) return new JsonResult(new { ok = false, message = "Dieses Gerät gibt es nicht mehr." });
        var result = await actions.RunAsync(device, AgentActions.PackageTest, new Dictionary<string, string> { ["repository"] = JsonSerializer.Serialize(described) }, User.Identity?.Name ?? "unbekannt", ct);
        await audit.WriteAsync("packages.test", agent, r.Name, ct, result.Failure());
        return new JsonResult(new { result.Ok, result.Message });
    }

    /// <summary>Richtet Chocolatey auf allen Geräten ein, auf denen es noch fehlt. Läuft über dieselbe Warteschlange wie die Übernahmen.</summary>
    public async Task<IActionResult> OnPostSetupAsync(CancellationToken ct)
    {
        await OnGetAsync(ct);
        if (!CanSetup) return Forbid();
        var missing = Devices.Where(d => d.Missing).ToList();
        if (missing.Count == 0) return Back("Chocolatey ist überall eingerichtet oder die Einrichtung läuft schon.");
        db.PackageTakeovers.AddRange(missing.Select(d => new PackageTakeoverEntity { Id = Guid.NewGuid(), AgentId = d.Id, Source = PackageRepositories.Choco, Name = "Chocolatey", RequestedBy = User.Identity?.Name ?? "unbekannt", CreatedUtc = DateTimeOffset.UtcNow }));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { return Back("Die Einrichtung ist gerade schon beauftragt worden."); }
        await audit.WriteAsync("packages.takeover", "Chocolatey", $"einrichten, {missing.Count} {(missing.Count == 1 ? "Gerät" : "Geräte")}", ct);
        return Back($"Einrichtung auf {missing.Count} {(missing.Count == 1 ? "Gerät" : "Geräten")} beauftragt. Was offline ist, holt sie nach.");
    }

    private RedirectToPageResult Back(string message, bool bad = false)
    {
        (Message, MessageBad) = (message, bad);
        return RedirectToPage();
    }
}
