using System.Text.Json;
using Bastion.Server.AdminPasswords;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Infrastructure;
using Bastion.Server.Recent;
using Bastion.Server.RustDesk;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Infrastructure;

/// <summary>Inventar (ab 0.56.0): Software, Hardware, BitLocker, Dienste, Netzwerk und Rollen über alle Kunden, aus dem gespeicherten Inventar.</summary>
public sealed class IndexModel(BastionDbContext db, UserAccess userAccess, InfraDevices devices, InfraGroups groups) : PageModel
{
    public InfraSection Section { get; private set; } = InfraSection.All[0];
    public IReadOnlyList<(Guid Id, string Name)> Customers { get; private set; } = [];
    public IReadOnlyList<string> Tags { get; private set; } = [];
    public bool CanSeeUnassigned { get; private set; }
    public List<DeviceViews.View> Views { get; private set; } = [];
    public ColumnLayout Columns { get; private set; } = new(Columns: null);

    public async Task<IActionResult> OnGetAsync(string? section, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (string.IsNullOrEmpty(section))
            return InfraSection.All.FirstOrDefault(s => s.Allowed(access)) is { } first ? Redirect($"/infrastructure/{first.Key}") : Forbid();
        if (InfraSection.Find(section) is not { } found) return NotFound();
        if (!found.Allowed(access)) return Forbid();
        Section = found;
        CanSeeUnassigned = access.HasGlobal(Permissions.DevicesViewInventory) && access.HasGlobal(found.Permission);
        var customers = await InfraDevices.Query(db, access, found, new()).Where(a => a.Site != null)
            .Select(a => new { a.Site!.CustomerId, a.Site.Customer!.Name, a.Site.Customer.Tags }).ToListAsync(ct);
        Customers = customers.DistinctBy(c => c.CustomerId).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Select(c => (c.CustomerId, c.Name)).ToList();
        Tags = customers.DistinctBy(c => c.CustomerId).Where(c => access.Has(Permissions.CustomersView, c.CustomerId)).SelectMany(c => c.Tags)
            .Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList();
        var profile = await db.Users.AsNoTracking().Where(u => u.Id == userAccess.UserId).Select(u => new { u.InfraViewsJson, u.HardwareColumnsJson }).FirstOrDefaultAsync(ct);
        Views = InfraProfile.Of(DeviceViews.Parse(profile?.InfraViewsJson), found.Key);
        Columns = ColumnLayouts.Hardware(profile?.HardwareColumnsJson);
        return Page();
    }

    /// <summary>Zeilen für Hardware, BitLocker, Netzwerk und RustDesk.</summary>
    public async Task<IActionResult> OnGetRowsAsync(string? section, string? customer, string? tag, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (InfraSection.Find(section) is not { Grouped: false } found) return NotFound();
        if (!found.Allowed(access)) return Forbid();
        var (rows, custom) = await devices.RowsAsync(access, found, new(customer, tag), ct);
        return new JsonResult(new { rows, custom, missing = await devices.MissingAsync(access, found, new(customer, tag), ct) });
    }

    /// <summary>Geräte, auf denen der Benutzer in diesem Bereich etwas anlegen darf (ab 0.71.0), etwa eine Freigabe.</summary>
    public async Task<IActionResult> OnGetAreaDevicesAsync(string? section, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (InfraSection.Find(section) is not { } found || InfraDevices.KindOf(found) is not { } kind) return NotFound();
        if (!found.Allowed(access)) return Forbid();
        return new JsonResult(await devices.TargetsAsync(access, found, kind, ct));
    }

    /// <summary>Für „RustDesk-Zugangsdaten anzeigen“ (ab 0.70.2): die ID und ob es ein Passwort gibt, das Passwort selbst nicht.</summary>
    public async Task<IActionResult> OnGetRustDeskInfoAsync(Guid id, [FromServices] RustDeskService rustDesk, [FromServices] Bastion.Server.Remote.RemoteGate gate, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        if (await RustDeskDeviceAsync(id, ct) is not { } agent) return NotFound();
        if (await gate.DenyAsync(agent, ct, Bastion.Server.Remote.RemoteFunctions.RustDesk) is { } locked) return new JsonResult(new { ok = false, message = locked });
        if (await db.RustDeskDevices.AsNoTracking().FirstOrDefaultAsync(r => r.AgentId == id, ct) is not { } row) return NotFound();
        var access = await rustDesk.AccessAsync(db, agent, row.Access, ct);
        var known = rustDesk.UsablePasswordOf(row, access) is not null;
        return new JsonResult(new { name = agent.Hostname, id = row.RustDeskId, password = known, why = known ? null : RustDeskService.NoPassword(row, access) });
    }

    private async Task<AgentEntity?> RustDeskDeviceAsync(Guid id, CancellationToken ct)
        => await InfraDevices.Query(db, await userAccess.GetAsync(ct), InfraSection.Find("rustdesk")!, new()).Include(a => a.Site!.Customer).FirstOrDefaultAsync(a => a.Id == id, ct);

    /// <summary>Passwort eines Geräts anzeigen oder kopieren (ab 0.64.0).</summary>
    public async Task<IActionResult> OnPostRustDeskPasswordAsync(Guid id, bool copy, [FromServices] RustDeskService rustDesk, [FromServices] AuditLog audit, [FromServices] Bastion.Server.Remote.RemoteGate gate, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var agent = await RustDeskDeviceAsync(id, ct);
        if (agent is null) return NotFound();
        if (await gate.DenyAsync(agent, ct, Bastion.Server.Remote.RemoteFunctions.RustDesk) is { } locked) return new JsonResult(new { ok = false, message = locked });
        var row = await db.RustDeskDevices.AsNoTracking().FirstOrDefaultAsync(r => r.AgentId == id, ct);
        if (row is null || rustDesk.UsablePasswordOf(row, await rustDesk.AccessAsync(db, agent, row.Access, ct)) is not { } password)
            return new JsonResult(new { ok = false, message = "Für dieses Gerät ist kein Passwort hinterlegt." });
        // Erst protokollieren, dann das Passwort herausgeben.
        await audit.WriteAsync("rustdesk.password.view", agent, $"ID {row.RustDeskId ?? "unbekannt"}, {(copy ? "kopiert" : "angezeigt")}", ct);
        return new JsonResult(new { ok = true, password });
    }

    // ---- Admin-Kennwörter (ab 0.70.0), auch für die Karte am Gerät ----
    private async Task<(AgentEntity? Agent, bool View, bool Rotate)> AdminDeviceAsync(Guid id, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var agent = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView).Include(a => a.Site!.Customer).FirstOrDefaultAsync(a => a.Id == id, ct);
        return (agent, access.Has(Permissions.AdminPasswordsViewCurrent, agent?.Site?.CustomerId), access.Has(Permissions.AdminPasswordsRotateChange, agent?.Site?.CustomerId));
    }

    public async Task<IActionResult> OnGetPasswordStateAsync(Guid id, [FromServices] PasswordRules rules, [FromServices] AgentConnectionTracker tracker, [FromServices] Bastion.Server.Assignments.ScheduleZones zones, CancellationToken ct)
    {
        var (agent, view, rotate) = await AdminDeviceAsync(id, ct);
        if (agent is null) return NotFound();
        if (!view && !rotate) return Forbid();
        return new JsonResult(await AdminPasswordViews.ForAsync(db, rules, agent, tracker.IsConnected(id), view, rotate, ct, zones.Of(id)));
    }

    /// <param name="view">Kennung des Fensters. Bei „Sofort“ wechselt das Kennwort, sobald es zu ist.</param>
    public async Task<IActionResult> OnPostPasswordShowAsync(Guid id, Guid password, bool copy, string? reason, Guid view, [FromServices] PasswordVault vault, [FromServices] PasswordRules rules, [FromServices] AdminPasswordService service,
        [FromServices] AuditLog audit, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var (agent, allowed, _) = await AdminDeviceAsync(id, ct);
        if (agent is null) return NotFound();
        if (!allowed) return Forbid();
        reason = AdminPasswordViews.CleanReason(reason);
        if (reason.Length == 0 && (await rules.ForAsync(db, id, ct)).Rule.AskReason) return new JsonResult(new { ok = false, message = AdminPasswordViews.ReasonMissing });
        await service.HoldAsync(db, id, view, true, ct);
        return await AdminPasswordViews.RevealAsync(db, vault, audit, agent, password, copy, User.Identity?.Name ?? "", reason, ct) is { } plain ? new JsonResult(new { ok = true, password = plain })
            : new JsonResult(new { ok = false, message = vault.Problem ?? "Das Kennwort lässt sich nicht lesen. Der Schlüssel im Datenverzeichnis ist nicht mehr derselbe." });
    }

    /// <summary>Das Fenster mit dem Kennwort ist noch offen oder wurde gerade geschlossen.</summary>
    public async Task<IActionResult> OnPostPasswordHoldAsync(Guid id, Guid view, bool open, [FromServices] AdminPasswordService service, CancellationToken ct)
    {
        var (agent, allowed, _) = await AdminDeviceAsync(id, ct);
        if (agent is null) return NotFound();
        if (!allowed) return Forbid();
        await service.HoldAsync(db, id, view, open, ct);
        return new JsonResult(new { ok = true });
    }

    /// <summary>Das Admin-Konto für eine Zeit einschalten und einblenden.</summary>
    public async Task<IActionResult> OnPostPasswordOpenAsync(Guid id, int minutes, string? reason, [FromServices] PasswordRules rules, [FromServices] AdminPasswordService service, [FromServices] AuditLog audit, CancellationToken ct)
    {
        var (agent, allowed, _) = await AdminDeviceAsync(id, ct);
        if (agent is null) return NotFound();
        if (!allowed) return Forbid();
        reason = AdminPasswordViews.CleanReason(reason);
        if (reason.Length == 0 && (await rules.ForAsync(db, id, ct)).Rule.AskReason) return new JsonResult(new { ok = false, message = AdminPasswordViews.ReasonMissing });
        var (ok, message) = await service.OpenAsync(db, audit, agent, minutes, reason, User.Identity?.Name ?? "", ct);
        return new JsonResult(new { ok, message });
    }

    public async Task<IActionResult> OnPostPasswordRotateAsync(Guid id, [FromServices] AdminPasswordService service, [FromServices] AuditLog audit, CancellationToken ct)
    {
        var (agent, _, rotate) = await AdminDeviceAsync(id, ct);
        if (agent is null) return NotFound();
        if (!rotate) return Forbid();
        await audit.WriteAsync("adminpassword.rotate", agent, "", ct);
        var (ok, message) = await service.RequestAsync(db, id, User.Identity?.Name ?? "", ct);
        return new JsonResult(new { ok, message });
    }

    /// <summary>Eine Seite Programme, Dienste oder Rollen.</summary>
    public async Task<IActionResult> OnGetGroupsAsync(string? section, string? customer, string? tag, string? platform, string? q, string? sub, string? sort, bool desc, int p, int per, string? cols, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (InfraSection.Find(section) is not { Grouped: true } found) return NotFound();
        if (!found.Allowed(access)) return Forbid();
        var ids = await devices.IdsAsync(access, found, new(customer, tag, platform), ct);
        var list = await groups.ListAsync(found.Key, ids, new(Short(q), Short(sub), sort, desc, p, per, ColumnValues(cols)), ct);
        return new JsonResult(new { total = list.FirstOrDefault()?.Total ?? 0, items = list.Select(g => new { g.Key, g.Title, g.Sub, g.Kind, g.Extra, g.Devices }) });
    }

    /// <summary>Mit vielen gewählten Werten passt die Anfrage nicht mehr in eine Adresse.</summary>
    public Task<IActionResult> OnPostGroupsAsync(string? section, string? customer, string? tag, string? platform, string? q, string? sub, string? sort, bool desc, int p, int per, string? cols, CancellationToken ct)
        => OnGetGroupsAsync(section, customer, tag, platform, q, sub, sort, desc, p, per, cols, ct);

    /// <summary>Werte für den Filter im Spaltenkopf als [Wert, Anzahl].</summary>
    public async Task<IActionResult> OnGetValuesAsync(string? section, string? customer, string? tag, string? platform, string? q, string? sub, string? col, string? cols, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (InfraSection.Find(section) is not { Grouped: true } found) return NotFound();
        if (!found.Allowed(access)) return Forbid();
        if (!InfraGroups.CanFilter(col)) return BadRequest();
        var ids = await devices.IdsAsync(access, found, new(customer, tag, platform), ct);
        var values = await groups.ValuesAsync(found.Key, ids, col!, new(Short(q), Short(sub), Columns: ColumnValues(cols)), ct);
        return new JsonResult(values.Select(v => new object[] { v.Text, v.Count }));
    }

    public Task<IActionResult> OnPostValuesAsync(string? section, string? customer, string? tag, string? platform, string? q, string? sub, string? col, string? cols, CancellationToken ct)
        => OnGetValuesAsync(section, customer, tag, platform, q, sub, col, cols, ct);

    /// <summary>Gewählte Werte je Spalte aus dem Browser, ausgeschlossene mit „!“ davor. „(leer)“ steht dort für „ohne Angabe“.</summary>
    internal static IReadOnlyDictionary<string, string[]>? ColumnValues(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string[]?>>(json)?.Where(c => InfraGroups.CanFilter(c.Key) && c.Value is { Length: > 0 })
                .ToDictionary(c => c.Key, c => c.Value!.Where(v => v is not null && !v.Contains('\0')).ToArray());
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Eine leere Angabe heißt „ohne Hersteller“, eine fehlende „egal welcher“. ASP.NET macht aus beidem null.</summary>
    private string? Given(string name, string? value) => value ?? (Request.Query.ContainsKey(name) ? "" : null);

    /// <summary>Geräte hinter einem Programm, einem Dienst oder einer Rolle.</summary>
    public async Task<IActionResult> OnGetDevicesAsync(string? section, string? customer, string? tag, string? platform, string? key, string? sub, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (InfraSection.Find(section) is not { Grouped: true } found) return NotFound();
        if (!found.Allowed(access)) return Forbid();
        if (string.IsNullOrEmpty(key)) return BadRequest();
        var scope = new InfraDevices.Scope(customer, tag, platform);
        var entries = await groups.DevicesAsync(found.Key, await devices.IdsAsync(access, found, scope, ct), key, Given("sub", sub), ct);
        var ids = entries.Select(e => e.Id).Distinct().ToArray();
        var names = await InfraDevices.Query(db, access, found, scope).Where(a => ids.Contains(a.Id))
            .Select(a => new { a.Id, a.Hostname, Site = a.Site == null ? null : a.Site.Name, Customer = a.Site == null ? null : a.Site.Customer!.Name }).ToDictionaryAsync(a => a.Id, ct);
        return new JsonResult(entries.Where(e => names.ContainsKey(e.Id)).OrderBy(e => names[e.Id].Hostname, StringComparer.OrdinalIgnoreCase).Select(e => new
        {
            e.Id, name = names[e.Id].Hostname, customer = names[e.Id].Customer, site = names[e.Id].Site, e.Text, e.More,
        }));
    }

    /// <summary>Einzelheiten für das Fenster beim Klick auf eine Zeile (ab 0.71.0).</summary>
    public async Task<IActionResult> OnGetDetailAsync(string? section, Guid id, string? key, string? sub, string? text, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (InfraSection.Find(section) is not { } found) return NotFound();
        if (!found.Allowed(access)) return Forbid();
        return await InfraDevices.Query(db, access, found, new()).FirstOrDefaultAsync(a => a.Id == id, ct) is { } agent ? new JsonResult(InfraDetails.Of(found.Key, agent, key, Given("sub", sub), Given("text", text))) : NotFound();
    }

    private static string? Short(string? s) => s is { Length: > 200 } ? s[..200] : s;
}
