using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Customers;

/// <summary>Kunde oder Standort, der gelöscht wird oder werden soll.</summary>
/// <param name="SiteId">null = der ganze Kunde.</param>
/// <param name="RequestedUtc">Wird gerade gelöscht, seit wann.</param>
/// <param name="ByCustomer">Der Standort verschwindet, weil sein Kunde gelöscht wird.</param>
public sealed record DeletionPlace(Guid CustomerId, Guid? SiteId, string Name, string Customer, DateTimeOffset? RequestedUtc, string? By, bool ByCustomer = false)
{
    public bool IsSite => SiteId is not null;
    public string Path => IsSite ? $"{Customer} · {Name}" : Name;
    /// <summary>Eigene Seite, dort stehen auch die Formulare.</summary>
    public string Url => IsSite ? $"/sites/{SiteId}" : $"/customers/{CustomerId}";
}

/// <param name="State">Stand der Deinstallation, null = noch nichts angefordert oder ein Netzwerkgerät.</param>
public sealed record DeletionDevice(Guid Id, string Name, string Site, bool Network, bool Online, RemovalState? State);

/// <summary>Was beim Löschen verschwindet, für die Rückfrage und den Hinweis auf der Seite.</summary>
/// <param name="Denied">Warum der Benutzer das nicht löschen darf, sonst null.</param>
public sealed record DeletionPreview(DeletionPlace Place, IReadOnlyList<string> Sites, IReadOnlyList<DeletionDevice> Devices, string? Denied)
{
    public IReadOnlyList<DeletionDevice> Agents => [.. Devices.Where(d => !d.Network)];
    /// <summary>Wo der Agent noch weg muss. Wo nur ein Rest geblieben ist, gibt es niemanden mehr, auf den man warten könnte.</summary>
    public IReadOnlyList<DeletionDevice> Waiting => [.. Agents.Where(d => d.State?.Gone != true)];

    /// <summary>Für js/place-delete.js und die API.</summary>
    public object ForPage() => new
    {
        site = Place.IsSite, name = Place.Name, requested = Place.RequestedUtc, by = Place.By, byCustomer = Place.ByCustomer, denied = Denied, sites = Sites, word = Pages.Devices.DetailsModel.ShownWord,
        devices = Devices.Select(d => new { id = d.Id, name = d.Name, site = d.Site, network = d.Network, online = d.Online, state = d.State?.Label, stateKey = d.State?.Key, tip = d.State?.Tip, gone = d.State?.Gone == true }),
    };
}

/// <param name="Gone">Schon weg. Sonst verschwindet der Eintrag, sobald alle Agents weg sind.</param>
public sealed record DeletionResult(bool Ok, bool Gone, string Message);

/// <summary>
/// Kunden und Standorte samt Geräten löschen (ab 0.98.0). Zwei Wege: Der Eintrag bleibt als „Wird gelöscht“ stehen, bis sich alle Agents
/// deinstalliert haben. Oder alles verschwindet sofort, dann deinstalliert sich jeder Agent, sobald er sich das nächste Mal meldet
/// (<see cref="RemovedAgents"/>). Ohne Deinstallation geht es nicht, sonst liefen Agents weiter, die zu nichts mehr gehören.
/// </summary>
public sealed class PlaceDeletion(BastionDbContext db, Uninstalls uninstalls, RemovedAgents removed, AgentConnectionTracker tracker, NetworkDeviceService network, AuditLog audit, TimeProvider time, ILogger<PlaceDeletion> logger)
{
    /// <summary>So viele Namen passen in eine Meldung. Die Rückfrage zeigt alle.</summary>
    private const int MaxNames = 10;

    public async Task<DeletionPlace?> FindAsync(Guid? customer, Guid? site, CancellationToken ct)
        => site is { } id
            ? await db.Sites.AsNoTracking().Where(s => s.Id == id).Select(s => new DeletionPlace(s.CustomerId, s.Id, s.Name, s.Customer!.Name,
                s.Customer.DeletionRequestedUtc ?? s.DeletionRequestedUtc, s.Customer.DeletionRequestedUtc != null ? s.Customer.DeletionBy : s.DeletionBy, s.Customer.DeletionRequestedUtc != null)).FirstOrDefaultAsync(ct)
            : await db.Customers.AsNoTracking().Where(c => c.Id == customer).Select(c => new DeletionPlace(c.Id, null, c.Name, c.Name, c.DeletionRequestedUtc, c.DeletionBy, false)).FirstOrDefaultAsync(ct);

    private IQueryable<AgentEntity> Agents(DeletionPlace p) => p.SiteId is { } site ? db.Agents.Where(a => a.SiteId == site) : db.Agents.Where(a => a.Site!.CustomerId == p.CustomerId);
    private IQueryable<NetworkDeviceEntity> Network(DeletionPlace p) => p.SiteId is { } site ? db.NetworkDevices.Where(d => d.SiteId == site) : db.NetworkDevices.Where(d => d.CustomerId == p.CustomerId);

    /// <summary>Was darin steckt und ob der Benutzer es löschen darf. Namen sieht nur, wer die Geräte auch sonst sieht.</summary>
    public async Task<DeletionPreview> PreviewAsync(DeletionPlace place, EffectiveAccess access, CancellationToken ct)
    {
        var sites = place.IsSite ? [] : await db.Sites.AsNoTracking().Where(s => s.CustomerId == place.CustomerId).OrderBy(s => s.Name).Select(s => s.Name).ToListAsync(ct);
        var agents = await Agents(place).AsNoTracking().Include(a => a.Site).WithoutInventory().ToListAsync(ct);
        var devices = agents.Select(a => new DeletionDevice(a.Id, a.Hostname, a.Site?.Name ?? "", false, tracker.IsConnected(a.Id), RemovalState.Of(a)))
            .Concat((await Network(place).AsNoTracking().Select(d => new { d.Id, d.Name, Site = d.Site!.Name, d.Online }).ToListAsync(ct)).Select(d => new DeletionDevice(d.Id, d.Name, d.Site ?? "", true, d.Online == true, null)))
            .OrderBy(d => d.Network).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var sees = access.Has(Permissions.DevicesView, place.CustomerId);
        return new(place, sites, sees ? devices : [], Denied(place, devices, access));
    }

    private static string? Denied(DeletionPlace place, IReadOnlyList<DeletionDevice> devices, EffectiveAccess access)
    {
        bool Has(string right) => access.Has(right, place.CustomerId);
        if (!Has(place.IsSite ? Permissions.CustomersDeleteSite : Permissions.CustomersDeleteCustomer)) return place.IsSite ? "Du darfst Standorte nicht löschen." : "Du darfst Kunden nicht löschen.";
        if (devices.Count == 0) return null;
        var missing = new[] { (Permissions.DevicesView, true), (Permissions.DevicesRemoveDevice, devices.Any(d => !d.Network)), (Permissions.DevicesRemoveNetdevice, devices.Any(d => d.Network)), (Permissions.AgentsUninstall, devices.Any(d => !d.Network)) }
            .Where(r => r.Item2 && !Has(r.Item1)).Select(r => $"„{Permissions.LabelOf(r.Item1)}“").ToList();
        return missing.Count == 0 ? null
            : $"{(place.IsSite ? "Am Standort" : "Beim Kunden")} „{place.Name}“ {Still(devices.Count)}. Um sie mitzulöschen, "
                + (missing.Count == 1 ? $"fehlt dir das Recht {missing[0]}." : $"fehlen dir die Rechte {string.Join(", ", missing.SkipLast(1))} und {missing[^1]}.");
    }

    private static string Still(int devices) => devices == 1 ? "ist noch 1 Gerät" : $"sind noch {devices} Geräte";
    internal static string Count(int devices) => devices == 1 ? "1 Gerät" : $"{devices} Geräte";

    /// <param name="withDevices">Der Benutzer weiß, dass Geräte darin sind und ihre Agents deinstalliert werden.</param>
    /// <param name="now">Alles sofort löschen, statt auf die Agents zu warten.</param>
    public async Task<DeletionResult> DeleteAsync(DeletionPlace place, bool withDevices, bool now, EffectiveAccess access, CancellationToken ct)
    {
        var preview = await PreviewAsync(place, access, ct);
        var what = $"{(place.IsSite ? "Standort" : "Kunde")} „{place.Name}“";
        if (preview.Denied is { } denied) return await RefuseAsync(denied);
        if (preview.Devices.Count > 0 && !withDevices)
            return await RefuseAsync($"{(place.IsSite ? "Am Standort" : "Beim Kunden")} „{place.Name}“ {Still(preview.Devices.Count)}: {Names(preview.Devices)}. Bestätige, dass sie mit gelöscht und ihre Agents deinstalliert werden.");
        if (place.ByCustomer) return new(false, false, $"{what} wird schon gelöscht, weil der Kunde „{place.Customer}“ gelöscht wird.");

        // Zuerst sperren, damit sich dazwischen kein Gerät mehr hier anmeldet.
        var asked = time.GetUtcNow();
        if (place.RequestedUtc is null) await MarkAsync(place, asked, audit.Actor, ct);
        var agents = preview.Waiting;
        if (agents.Count == 0 || now)
        {
            try { return await RemoveAsync(place, audit.Actor, ct); }
            catch (Exception ex) when (ex is DbUpdateException or Npgsql.PostgresException)
            {
                logger.LogWarning(ex, "{Kind} {Id} nicht gelöscht", place.IsSite ? "Standort" : "Kunde", place.SiteId ?? place.CustomerId);
                db.ChangeTracker.Clear();
                if (place.RequestedUtc is null) await MarkAsync(place, null, null, CancellationToken.None);
                return await RefuseAsync($"{what} ließ sich nicht löschen, weil sich darin gerade etwas geändert hat. Lade die Seite neu und versuch es noch einmal.");
            }
        }

        await audit.WriteAsync(place.IsSite ? "site.delete.request" : "customer.delete.request", Target(place), $"{Count(preview.Devices.Count)}: {Names(preview.Devices)}", ct);
        logger.LogInformation("{Kind} {Name} ({Id}) wird gelöscht, sobald {Count} Agents weg sind. Angefordert von {User}", place.IsSite ? "Standort" : "Kunde", AuditLog.OneLine(place.Name), place.SiteId ?? place.CustomerId, agents.Count, AuditLog.OneLine(audit.Actor));
        var ids = agents.Select(a => a.Id).ToList();
        foreach (var agent in await db.Agents.AsNoTracking().Where(a => ids.Contains(a.Id)).WithoutInventory().ToListAsync(ct))
        {
            if (RemovalState.Of(agent)?.Key == RemovalState.Running) continue;
            var online = tracker.IsConnected(agent.Id);
            if (agent.RemovalRequestedUtc is null || agent.UninstallFailedUtc is not null) await audit.WriteAsync("device.uninstall", agent, $"mit {what}, " + (online ? "sofort" : "sobald das Gerät online ist"), ct);
            await uninstalls.RequestAsync(agent, ct);
        }
        var away = agents.Count(a => !a.Online);
        return new(true, false, $"{what} ist zum Löschen vorgemerkt und verschwindet, sobald {(agents.Count == 1 ? "der Agent weg ist" : $"alle {agents.Count} Agents weg sind")}."
            + (away == 0 ? "" : away == 1 ? " 1 Gerät ist gerade offline." : $" {away} Geräte sind gerade offline."));

        async Task<DeletionResult> RefuseAsync(string problem)
        {
            await audit.WriteAsync(place.IsSite ? "site.delete" : "customer.delete", Target(place), ct: ct, error: problem);
            return new(false, false, problem);
        }
    }

    private static string Names(IReadOnlyList<DeletionDevice> devices)
        => string.Join(", ", devices.Take(MaxNames).Select(d => d.Name)) + (devices.Count > MaxNames ? $" und {devices.Count - MaxNames} weitere" : "");

    private static AuditTarget Target(DeletionPlace p) => new(p.IsSite ? "site" : "customer", p.Name) { Id = p.SiteId ?? p.CustomerId, SiteId = p.SiteId, CustomerId = p.CustomerId };

    private async Task MarkAsync(DeletionPlace p, DateTimeOffset? at, string? by, CancellationToken ct)
    {
        by = by is null ? null : AgentHub.Clip(by, 64);
        if (p.SiteId is { } site) await db.Sites.Where(s => s.Id == site).ExecuteUpdateAsync(s => s.SetProperty(x => x.DeletionRequestedUtc, at).SetProperty(x => x.DeletionBy, by), ct);
        else await db.Customers.Where(c => c.Id == p.CustomerId).ExecuteUpdateAsync(s => s.SetProperty(x => x.DeletionRequestedUtc, at).SetProperty(x => x.DeletionBy, by), ct);
    }

    /// <summary>Löscht alles in einem Zug. Agents, die es noch gibt, merkt sich Bastion für später.</summary>
    private async Task<DeletionResult> RemoveAsync(DeletionPlace place, string by, CancellationToken ct)
    {
        List<AgentEntity> agents;
        List<NetworkDeviceEntity> devices;
        List<SiteEntity> sites;
        Guid?[] monitors;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            agents = await Agents(place).AsNoTracking().Include(a => a.Site).WithoutInventory().ToListAsync(ct);
            devices = await Network(place).AsNoTracking().ToListAsync(ct);
            sites = await db.Sites.AsNoTracking().Where(s => place.SiteId == null ? s.CustomerId == place.CustomerId : s.Id == place.SiteId).ToListAsync(ct);
            removed.Remember(agents.Select(a => (a, $"{place.Customer} · {a.Site?.Name}")), _ => by);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();

            var (agentIds, deviceIds, siteIds) = (agents.ConvertAll(a => a.Id), devices.ConvertAll(d => d.Id), sites.ConvertAll(s => s.Id));
            monitors = [.. devices.Select(d => d.MonitorId).Where(m => m is { } id && !agentIds.Contains(id)).Distinct()];
            await db.NetworkDevices.Where(d => deviceIds.Contains(d.Id)).ExecuteDeleteAsync(ct);
            // Was im Archiv liegt, geht mit. Meldet sich so ein Agent doch noch, deinstalliert er sich.
            var archived = await DeviceArchive.Archived(db).AsNoTracking().Include(a => a.Site).Where(a => siteIds.Contains(a.SiteId!.Value)).WithoutInventory().ToListAsync(ct);
            if (archived.Count > 0)
            {
                removed.Remember(archived.Select(a => (a, $"{place.Customer} · {a.Site?.Name}")), _ => by);
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
                var old = archived.ConvertAll(a => a.Id);
                await DeviceArchive.Archived(db).Where(a => old.Contains(a.Id)).ExecuteDeleteAsync(ct);
                await CustomFields.CustomFieldService.RemoveTargetsAsync(db, [.. old], ct);
            }
            await db.Agents.Where(a => agentIds.Contains(a.Id)).ExecuteDeleteAsync(ct);
            await db.Sites.Where(s => siteIds.Contains(s.Id)).ExecuteDeleteAsync(ct);
            if (!place.IsSite) await db.Customers.Where(c => c.Id == place.CustomerId).ExecuteDeleteAsync(ct);
            await CustomFields.CustomFieldService.RemoveTargetsAsync(db, [.. agentIds, .. deviceIds, .. siteIds, .. place.IsSite ? Array.Empty<Guid>() : [place.CustomerId]], ct);
            await tx.CommitAsync(ct);
        }

        var what = $"{(place.IsSite ? "Standort" : "Kunde")} „{place.Name}“";
        var left = agents.Where(a => !UninstallFailure.IsGone(a)).ToList();
        logger.LogInformation("{What} ({Id}) gelöscht von {User}: {Sites} Standorte, {Agents} Geräte mit Agent, {Network} Netzwerkgeräte. {Left} Agents deinstallieren sich, sobald sie sich melden", AuditLog.OneLine(what), place.SiteId ?? place.CustomerId, AuditLog.OneLine(by), sites.Count, agents.Count, devices.Count, left.Count);
        // Ab hier ist alles gelöscht. Ein Abbruch der Anfrage soll den Rest nicht mehr aufhalten.
        foreach (var a in agents)
            await WriteAsync("device.remove", new("device", a.Hostname) { AgentId = a.Id, CustomerId = place.CustomerId }, left.Contains(a) ? $"mit {what}, der Agent deinstalliert sich bei der nächsten Meldung" : $"mit {what}");
        foreach (var d in devices) await WriteAsync("netdevice.remove", d, $"{NetworkDeviceKinds.Find(d.Kind).Label}, {d.Host}, mit {what}");
        foreach (var s in place.IsSite ? [] : sites) await WriteAsync("site.delete", s, $"mit {what}");
        await WriteAsync(place.IsSite ? "site.delete" : "customer.delete", Target(place), agents.Count + devices.Count == 0 ? "" : $"mit {(agents.Count + devices.Count == 1 ? "1 Gerät" : $"{agents.Count + devices.Count} Geräten")}");
        // Die Agents verbinden sich gleich neu und bekommen dann den Auftrag. Wer schon dabei ist, soll in Ruhe fertig werden.
        foreach (var a in left.Where(a => RemovalState.Of(a)?.Key != RemovalState.Running)) tracker.Abort(a.Id);
        if (monitors.Length > 0) await network.RefreshMonitorsAsync(monitors, CancellationToken.None);

        return new(true, true, $"{what} wurde gelöscht."
            + (left.Count == 0 ? "" : left.Count == 1 ? " Der Agent deinstalliert sich, sobald er sich meldet." : $" Die {left.Count} Agents deinstallieren sich, sobald sie sich melden."));

        Task WriteAsync(string action, AuditTarget target, string details) => audit.WriteAsAsync(audit.UserId, by, action, target, details, CancellationToken.None, ip: audit.UserId is null ? "" : null);
    }

    /// <summary>Löscht jeden Kunden und Standort, der nur noch auf seine Agents gewartet hat und jetzt keine mehr hat.</summary>
    public async Task<int> FinishAsync(CancellationToken ct)
    {
        // Wo nur ein Rest geblieben ist, kommt kein Agent mehr, der noch etwas melden könnte.
        var gone = (await db.Agents.AsNoTracking().Where(a => a.UninstallFailedUtc != null && (a.Site!.DeletionRequestedUtc != null || a.Site.Customer!.DeletionRequestedUtc != null)).WithoutInventory().ToListAsync(ct))
            .Where(UninstallFailure.IsGone).Select(a => a.Id).ToList();
        var places = await db.Customers.AsNoTracking().Where(c => c.DeletionRequestedUtc != null && !db.Agents.Any(a => a.Site!.CustomerId == c.Id && !gone.Contains(a.Id)))
            .Select(c => new DeletionPlace(c.Id, null, c.Name, c.Name, c.DeletionRequestedUtc, c.DeletionBy, false)).ToListAsync(ct);
        places.AddRange(await db.Sites.AsNoTracking().Where(s => s.DeletionRequestedUtc != null && s.Customer!.DeletionRequestedUtc == null && !db.Agents.Any(a => a.SiteId == s.Id && !gone.Contains(a.Id)))
            .Select(s => new DeletionPlace(s.CustomerId, s.Id, s.Name, s.Customer!.Name, s.DeletionRequestedUtc, s.DeletionBy, false)).ToListAsync(ct));
        var done = 0;
        foreach (var place in places)
            try { if ((await RemoveAsync(place, place.By ?? AuditLog.SystemActor, ct)).Gone) done++; }
            catch (Exception ex) when (ex is DbUpdateException or Npgsql.PostgresException)
            {
                logger.LogWarning(ex, "{Kind} {Id} noch nicht gelöscht, neuer Versuch in einer Minute", place.IsSite ? "Standort" : "Kunde", place.SiteId ?? place.CustomerId);
                db.ChangeTracker.Clear();
            }
        return done;
    }

    /// <summary>Bricht das Löschen ab. Geräte, deren Agent schon dabei ist, verschwinden trotzdem.</summary>
    public async Task<DeletionResult> CancelAsync(DeletionPlace place, CancellationToken ct)
    {
        var what = $"{(place.IsSite ? "Standort" : "Kunde")} „{place.Name}“";
        if (place.ByCustomer) return new(false, false, $"Der Standort wird mit seinem Kunden „{place.Customer}“ gelöscht. Brich das auf der Seite des Kunden ab.");
        if (place.RequestedUtc is not { } since) return new(false, false, $"{what} wird gerade nicht gelöscht. Lade die Seite neu.");
        await MarkAsync(place, null, null, ct);
        var running = 0;
        // Was schon vorher einzeln entfernt werden sollte, bleibt vorgemerkt. Ebenso ein Standort, der für sich gelöscht wird.
        var agents = await Agents(place).AsNoTracking().Where(a => a.RemovalRequestedUtc >= since && (place.SiteId != null || a.Site!.DeletionRequestedUtc == null)).WithoutInventory().ToListAsync(ct);
        foreach (var agent in agents)
            if (await uninstalls.CancelAsync(agent, ct) is null) await audit.WriteAsync("device.remove.cancel", agent, ct: ct); else running++;
        await audit.WriteAsync(place.IsSite ? "site.delete.cancel" : "customer.delete.cancel", Target(place), ct: ct);
        logger.LogInformation("Löschen von {What} abgebrochen von {User}, {Running} Agents deinstallieren sich schon", AuditLog.OneLine(what), AuditLog.OneLine(audit.Actor), running);
        return new(true, false, "Löschen abgebrochen." + (running == 0 ? "" : running == 1 ? " Bei 1 Gerät läuft die Deinstallation schon, es verschwindet trotzdem." : $" Bei {running} Geräten läuft die Deinstallation schon, sie verschwinden trotzdem."));
    }

    // ---- Was währenddessen nicht mehr geht ----

    /// <summary>Kunden und Standorte, die gelöscht werden. Dort kommt nichts Neues mehr hinein.</summary>
    /// <returns>Meldung für den Benutzer, null = alles in Ordnung.</returns>
    public static async Task<string?> BlockedAsync(BastionDbContext db, Guid? customer, Guid? site, CancellationToken ct)
    {
        if (site is { } id && await db.Sites.AsNoTracking().Where(s => s.Id == id && (s.DeletionRequestedUtc != null || s.Customer!.DeletionRequestedUtc != null)).Select(s => s.Name).FirstOrDefaultAsync(ct) is { } name)
            return $"Der Standort „{name}“ wird gerade gelöscht. Wähle einen anderen oder brich das Löschen dort ab.";
        if (customer is { } c && await db.Customers.AsNoTracking().Where(x => x.Id == c && x.DeletionRequestedUtc != null).Select(x => x.Name).FirstOrDefaultAsync(ct) is { } other)
            return $"Der Kunde „{other}“ wird gerade gelöscht. Wähle einen anderen oder brich das Löschen dort ab.";
        return null;
    }
}
