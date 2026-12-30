using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using static Bastion.Server.Pages.Patching.IndexModel;

namespace Bastion.Server.Pages.Devices;

/// <summary>Geräte, die sich lange nicht gemeldet haben, und das Archiv (ab 0.114.0). Gezeichnet wird in old-devices.js.</summary>
[RequirePermission(Permissions.DevicesView)]
public sealed class OldModel(BastionDbContext db, UserAccess userAccess, DeviceArchive archive, AgentConnectionTracker tracker, TimeProvider time) : PageModel
{
    /// <summary>Kürzer zeigt die Liste nicht: Wer drei Wochen Urlaub hat, ist noch kein altes Gerät.</summary>
    public const int MinDays = 7, DefaultDays = 60, MaxDays = 3650, MaxDevices = 500;
    public static readonly IReadOnlyList<int> Choices = [30, 60, 90, 180, 365];

    private string By => User.FindFirst("bastion:display")?.Value ?? User.Identity?.Name ?? "";
    private static JsonResult Answer(bool ok, string message) => new(new { ok, message = Texts.Say(message) });

    public void OnGet() { }

    private IQueryable<AgentEntity> Visible(EffectiveAccess access, bool archived) => UserAccess.FilterDevices((archived ? DeviceArchive.Archived(db) : db.Agents).AsNoTracking(), access, Permissions.DevicesView);

    /// <summary>Alte Geräte oder das Archiv.</summary>
    /// <param name="days">Ohne Kontakt seit so vielen Tagen.</param>
    /// <param name="archived">true = das Archiv, dann zählt <paramref name="days"/> nicht.</param>
    public async Task<IActionResult> OnGetListAsync(int days = DefaultDays, bool archived = false, CancellationToken ct = default)
    {
        var access = await userAccess.GetAsync(ct);
        var now = time.GetUtcNow();
        var limit = now.AddDays(-Math.Clamp(days, MinDays, MaxDays));
        var rows = await Visible(access, archived).Where(a => archived || (a.LastSeenUtc ?? a.CreatedUtc) < limit).OrderBy(a => a.LastSeenUtc ?? a.CreatedUtc).Select(a => new
        {
            a.Id, a.Hostname, a.OsDescription, a.OsPlatform, a.DeviceType, a.DeviceTypeOverride, a.Manufacturer, a.Model, a.SerialNumber, a.LastUser, a.LastSeenUtc, a.CreatedUtc, a.RemovalRequestedUtc, a.ArchivedUtc, a.ArchivedBy, a.ArchivedNote, a.Tags,
            CustomerId = a.Site == null ? (Guid?)null : a.Site.CustomerId, Customer = a.Site == null ? null : a.Site.Customer!.Name, Site = a.Site == null ? null : a.Site.Name,
            // Schlüssel und Kennwörter wären mit dem Gerät weg.
            Keys = db.BitLockerKeys.Any(k => k.AgentId == a.Id), Watches = db.NetworkDevices.Count(d => d.MonitorId == a.Id),
        }).ToListAsync(ct);
        return new JsonResult(new
        {
            days, archive = await Visible(access, true).CountAsync(ct),
            rows = rows.Where(a => archived || !tracker.IsConnected(a.Id)).Select(a => new
            {
                a.Id, name = new Raw(a.Hostname), type = AgentEntity.TypeOf(a.OsPlatform, a.DeviceType, a.DeviceTypeOverride), system = new Raw(a.OsDescription), model = new Raw($"{a.Manufacturer} {a.Model}".Trim()), serial = new Raw(a.SerialNumber ?? ""), user = new Raw(a.LastUser ?? ""),
                customer = new Raw(a.Customer ?? ""), a.CustomerId, site = new Raw(a.Site ?? ""), tags = a.Tags.Select(t => new Raw(t)), seen = a.LastSeenUtc?.ToUnixTimeMilliseconds(), created = a.CreatedUtc.ToUnixTimeMilliseconds(),
                removing = a.RemovalRequestedUtc is not null, keys = a.Keys, watches = a.Watches, archived = a.ArchivedUtc?.ToUnixTimeMilliseconds(), by = new Raw(a.ArchivedBy ?? ""), note = new Raw(a.ArchivedNote ?? ""),
                mayArchive = access.Has(Permissions.DevicesArchive, a.CustomerId), mayDelete = access.Has(Permissions.DevicesRemoveDevice, a.CustomerId), mayUninstall = access.Has(Permissions.AgentsUninstall, a.CustomerId),
            }),
        });
    }

    private async Task<(List<AgentEntity> Agents, IActionResult? Denied)> PickAsync(string? ids, string permission, bool archived, CancellationToken ct)
    {
        var wanted = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(i => Guid.TryParse(i, out var id) ? id : Guid.Empty).Where(i => i != Guid.Empty).Distinct().Take(MaxDevices).ToList();
        if (wanted.Count == 0) return ([], BadRequest());
        var found = await Visible(await userAccess.GetAsync(ct), archived).Include(a => a.Site!.Customer).Where(a => wanted.Contains(a.Id)).WithoutInventory().ToListAsync(ct);
        if (found.Count == 0) return ([], Answer(false, archived ? "Diese Geräte sind nicht im Archiv." : "Diese Geräte gibt es nicht mehr."));
        var access = await userAccess.GetAsync(ct);
        var allowed = found.Where(a => access.Has(permission, a.Site?.CustomerId)).ToList();
        return allowed.Count == 0 ? ([], Answer(false, $"Dafür fehlt das Recht „{Permissions.LabelOf(permission)}“.")) : (allowed, null);
    }

    /// <summary>Geräte ins Archiv legen. Was gerade online ist, bleibt.</summary>
    /// <param name="ids">Geräte, durch Komma getrennt.</param>
    /// <param name="note">Notiz, zum Beispiel „Ersetzt durch PC-07“.</param>
    public async Task<IActionResult> OnPostArchiveAsync(string? ids, string? note, CancellationToken ct)
    {
        var (agents, denied) = await PickAsync(ids, Permissions.DevicesArchive, false, ct);
        if (denied is not null) return denied;
        if (CleanText.Of(note)?.Trim() is { Length: > DeviceArchive.MaxNote }) return Answer(false, $"Die Notiz darf höchstens {DeviceArchive.MaxNote} Zeichen lang sein.");
        var done = await archive.ArchiveAsync(agents, By, CleanText.Of(note), ct);
        if (done == 0) return Answer(false, agents.Select(a => DeviceArchive.Refuse(a, tracker.IsConnected(a.Id))).OfType<string>().FirstOrDefault() ?? "Es wurde nichts archiviert.");
        var left = agents.Count - done;
        return Answer(true, (done == 1 ? "1 Gerät archiviert." : $"{done} Geräte archiviert.") + (left == 0 ? "" : left == 1 ? " 1 Gerät ist online oder wird schon entfernt und bleibt." : $" {left} Geräte sind online oder werden schon entfernt und bleiben."));
    }

    /// <summary>Geräte aus dem Archiv zurückholen.</summary>
    /// <param name="ids">Geräte, durch Komma getrennt.</param>
    public async Task<IActionResult> OnPostRestoreAsync(string? ids, CancellationToken ct)
    {
        var (agents, denied) = await PickAsync(ids, Permissions.DevicesArchive, true, ct);
        if (denied is not null) return denied;
        var done = await archive.RestoreAsync(agents, ct);
        return Answer(true, done == 1 ? "1 Gerät ist wieder in der Geräteliste." : $"{done} Geräte sind wieder in der Geräteliste.");
    }

    /// <summary>Alte oder archivierte Geräte endgültig löschen, samt Verlauf, Notizen und gespeicherten Schlüsseln.</summary>
    /// <param name="ids">Geräte, durch Komma getrennt.</param>
    /// <param name="archived">true = aus dem Archiv.</param>
    /// <param name="uninstall">Meldet sich der Agent doch noch, soll er sich deinstallieren. Braucht das Recht „Agent deinstallieren“.</param>
    /// <param name="confirm">Das Wort „entfernen“ zur Bestätigung.</param>
    public async Task<IActionResult> OnPostDeleteAsync(string? ids, bool archived, bool uninstall, string? confirm, CancellationToken ct)
    {
        if (!DetailsModel.Confirms(confirm)) return Answer(false, $"Nicht gelöscht: Zum Bestätigen „{DetailsModel.ShownWord}“ eintippen.");
        var (agents, denied) = await PickAsync(ids, Permissions.DevicesRemoveDevice, archived, ct);
        if (denied is not null) return denied;
        var access = await userAccess.GetAsync(ct);
        if (uninstall && agents.Exists(a => !access.Has(Permissions.AgentsUninstall, a.Site?.CustomerId))) return Answer(false, $"Dafür fehlt das Recht „{Permissions.LabelOf(Permissions.AgentsUninstall)}“.");
        // Nur, was wirklich alt ist: Ein Gerät, das sich inzwischen gemeldet hat, löscht hier niemand.
        var online = agents.RemoveAll(a => tracker.IsConnected(a.Id));
        if (agents.Count == 0) return Answer(false, "Das Gerät ist inzwischen wieder online. Löschen geht dann nur noch auf seiner Seite.");
        var done = await archive.DeleteAsync(agents, By, uninstall, ct);
        return Answer(true, (done == 1 ? "1 Gerät gelöscht." : $"{done} Geräte gelöscht.") + (online == 0 ? "" : online == 1 ? " 1 Gerät ist wieder online und bleibt." : $" {online} Geräte sind wieder online und bleiben."));
    }
}
