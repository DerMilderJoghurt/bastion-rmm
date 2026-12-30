using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Microsoft365;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Customers;

/// <summary>Reiter „Microsoft 365“ (ab 0.115.0): verbinden, umbenennen, neu lesen und trennen. Was darin steht, zeigt die eigene Seite je Microsoft 365. Aufgerufen aus m365-connect.js.</summary>
public sealed partial class DetailsModel
{
    public int M365Count { get; private set; }

    private T Service<T>() where T : notnull => HttpContext.RequestServices.GetRequiredService<T>();
    private M365Tenants Clouds => Service<M365Tenants>();
    private bool Demo => Service<DemoMode>().Enabled;
    private static JsonResult Said(bool ok, string message) => new(new { ok, message });

    /// <summary>Alle Microsoft 365 des Kunden mit dem Wichtigsten aus jedem Bereich.</summary>
    public async Task<IActionResult> OnGetM365Async(Guid id, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.M365View, false, ct);
        if (customer is null) return denied!;
        var (now, rows) = (DateTimeOffset.UtcNow, new List<object>());
        foreach (var t in await db.M365Tenants.AsNoTracking().Where(t => t.CustomerId == id).OrderBy(t => t.Name).ThenBy(t => t.Id).ToListAsync(ct))
            rows.Add(new { tenant = M365Views.Head(t, Clouds.Reading(t.Id), Demo), tiles = await M365Views.TilesAsync(db, t, now, ct) });
        return new JsonResult(new { ok = true, rows }, Texts.Web);
    }

    private async Task<(M365TenantEntity? Tenant, IActionResult? Denied)> CloudAsync(Guid id, Guid tenant, string right, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, right, false, ct);
        if (customer is null) return (null, denied!);
        return await db.M365Tenants.FirstOrDefaultAsync(t => t.Id == tenant && t.CustomerId == id, ct) is { } found ? (found, null) : (null, Said(false, "Dieses Microsoft 365 ist nicht mehr verbunden."));
    }

    // ---- Verbinden ----

    private async Task<IActionResult> LinkAsync(Guid id, Func<Guid, CustomerEntity, Task<IActionResult>> run, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.M365Connect, false, ct);
        if (customer is null) return denied!;
        if (Demo) return Said(false, DemoMode.Refused);
        if (userAccess.UserId is not { } user) return Forbid();
        try { return await run(user, customer); }
        catch (MicrosoftSetupException e) { return Said(false, e.Message); }
    }

    /// <param name="tenant">Dieses erneuern, leer = ein weiteres verbinden.</param>
    /// <param name="manage">Auch die Rechte zum Ändern geben.</param>
    /// <param name="names">In den Berichten Namen statt Platzhalter zeigen.</param>
    /// <param name="keys">Auch das Recht, BitLocker-Schlüssel abzurufen.</param>
    public Task<IActionResult> OnPostM365ConnectAsync(Guid id, Guid? tenant, bool exchange, bool manage, bool names, bool keys, CancellationToken ct) => LinkAsync(id, async (user, _) =>
    {
        var (code, address, until) = await Clouds.StartAsync(user, id, tenant, exchange, manage, names, keys, ct);
        return new JsonResult(new { ok = true, code = new Patching.IndexModel.Raw(code), address, until = until.ToUnixTimeMilliseconds() });
    }, ct);

    public Task<IActionResult> OnPostM365ConnectedAsync(Guid id, CancellationToken ct) => LinkAsync(id, async (user, _) =>
        await Clouds.PollAsync(user, User.Identity?.Name ?? "", db, ct) is { } done ? await DoneAsync(done) : new JsonResult(new { ok = true, waiting = true }), ct);

    public Task<IActionResult> OnPostM365ConnectStopAsync(Guid id, CancellationToken ct) => LinkAsync(id, (user, _) => { Clouds.Stop(user); return Task.FromResult<IActionResult>(Said(true, "")); }, ct);

    /// <summary>Mit einer von Hand angelegten Anwendung verbinden oder erneuern.</summary>
    /// <param name="until">Bis wann das Geheimnis gilt, zum Beispiel 2027-12-31.</param>
    /// <param name="manage">Die Anwendung hat auch die Rechte zum Ändern, und Bastion darf sie benutzen.</param>
    /// <param name="keys">Die Anwendung darf auch BitLocker-Schlüssel abrufen.</param>
    public Task<IActionResult> OnPostM365ByHandAsync(Guid id, Guid? tenant, string? directory, string? app, string? secret, DateOnly? until, bool exchange, bool manage, bool keys, CancellationToken ct) => LinkAsync(id, async (_, _) =>
        await DoneAsync(await Clouds.ByHandAsync(db, id, tenant, directory, app, secret, until, exchange, manage, keys, User.Identity?.Name ?? "", ct)), ct);

    private async Task<IActionResult> DoneAsync(M365Tenants.Connected done)
    {
        await audit.WriteAsync(done.New ? "m365.connect" : "m365.renew", done.Tenant, (done.Account.Length > 0 ? $"Angemeldet war {done.Account}" : "Von Hand") + (done.Tenant.Manage ? ", mit Verwalten" : "") + (done.Tenant.Keys ? ", mit BitLocker-Schlüsseln" : ""), CancellationToken.None);
        return new JsonResult(new { ok = true, waiting = false, message = done.New ? "Verbunden. Bastion liest jetzt alles ein." : "Neu verbunden. Bastion liest jetzt alles ein.", id = done.Tenant.Id, account = new Patching.IndexModel.Raw(done.Account), note = done.Note });
    }

    // ---- Ändern ----

    /// <param name="hours">So oft liest Bastion alles neu, in Stunden.</param>
    public async Task<IActionResult> OnPostM365EditAsync(Guid id, Guid tenant, string? name, int? hours, CancellationToken ct)
    {
        var (t, denied) = await CloudAsync(id, tenant, Permissions.M365Connect, ct);
        if (t is null) return denied!;
        var text = Bastion.Server.Customers.Validation.Clean(name ?? t.Name, 101).Trim();
        if (text.Length is 0 or > 100) return Said(false, text.Length == 0 ? "Bitte einen Namen angeben." : "Der Name darf höchstens 100 Zeichen haben.");
        if (hours is { } h && !M365Tenants.Intervals.Contains(h)) return Said(false, $"Möglich sind alle {string.Join(", ", M365Tenants.Intervals)} Stunden.");
        List<string> changes = [.. text == t.Name ? Array.Empty<string>() : [$"Name: {t.Name} → {text}"], .. hours is { } next && next != t.IntervalHours ? [$"Neu lesen: alle {t.IntervalHours} h → alle {next} h"] : Array.Empty<string>()];
        (t.Name, t.IntervalHours) = (text, hours ?? t.IntervalHours);
        await db.SaveChangesAsync(ct);
        if (changes.Count > 0) await audit.WriteAsync("m365.update", t, string.Join(", ", changes), ct);
        return Said(true, "Gespeichert.");
    }

    /// <summary>Verwalten ein- oder ausschalten. Aus wirkt sofort, die Rechte bei Microsoft gehen beim nächsten Verbinden weg.</summary>
    /// <param name="on">true = Bastion darf hier etwas ändern.</param>
    public async Task<IActionResult> OnPostM365ManageAsync(Guid id, Guid tenant, bool on, CancellationToken ct)
    {
        var (t, denied) = await CloudAsync(id, tenant, Permissions.M365Connect, ct);
        if (t is null) return denied!;
        if (Demo) return Said(false, DemoMode.Refused);
        if (on && !t.Granted) return Said(false, "Die Anwendung hat bei Microsoft noch keine Rechte zum Ändern. Verbinde dieses Microsoft 365 neu und wähle dabei „Verwalten“.");
        if (t.Manage != on)
        {
            t.Manage = on;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(on ? "m365.manage.on" : "m365.manage.off", t, t.Domain, ct);
        }
        return Said(true, on ? "Verwalten ist eingeschaltet." : "Verwalten ist aus. Bastion liest hier nur noch.");
    }

    public async Task<IActionResult> OnPostM365ReadAsync(Guid id, Guid tenant, CancellationToken ct)
    {
        var (t, denied) = await CloudAsync(id, tenant, Permissions.M365Read, ct);
        if (t is null) return denied!;
        if (Demo) return Said(false, DemoMode.Refused);
        if (Clouds.Reading(tenant) is not null) return Said(true, "Bastion liest schon.");
        Clouds.ReadSoon(tenant);
        await audit.WriteAsync("m365.read", t, "", ct);
        return Said(true, "Bastion liest jetzt alles neu. Das dauert ein paar Minuten.");
    }

    public async Task<IActionResult> OnPostM365DisconnectAsync(Guid id, Guid tenant, CancellationToken ct)
    {
        var (t, denied) = await CloudAsync(id, tenant, Permissions.M365Disconnect, ct);
        if (t is null) return denied!;
        await Clouds.RemoveAsync(db, t, ct);
        await audit.WriteAsync("m365.disconnect", t, t.Domain, ct);
        return Said(true, $"„{t.Name}“ ist getrennt.");
    }
}
