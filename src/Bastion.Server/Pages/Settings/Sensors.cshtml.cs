using System.Text.Json;
using Bastion.Sensors;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Sensors;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Sensoren mit ihren Versionen: suchen, hochladen, an Testgeräten ausprobieren und freigeben (ab 0.76.0).</summary>
[RequirePermission(Permissions.SettingsManage, global: true)]
public sealed class SensorsModel(BastionDbContext db, SensorCatalog catalog, SensorSource source, UserAccess userAccess, Checks.CheckService checks, AgentConnectionTracker tracker, AuditLog audit) : PageModel
{
    public bool CanRelease { get; private set; }

    public async Task OnGetAsync(CancellationToken ct) => CanRelease = await MayAsync(ct);

    private async Task<bool> MayAsync(CancellationToken ct) => (await userAccess.GetAsync(ct)).HasGlobal(Permissions.AgentsRelease);

    public sealed record VersionRow(Guid? Id, [property: AsIs] string Version, string Source, [property: AsIs] DateTimeOffset? AddedUtc, [property: AsIs] string? AddedBy, long Size, bool Released, bool Active, [property: AsIs] string? NeedsServer, [property: AsIs] string MinAgent, IReadOnlyList<Guid> Test);
    public sealed record Row([property: AsIs] string Id, string Name, string Category, string Description, IReadOnlyList<string> Tags, int IntervalSeconds, string? Platforms, int Checks, IReadOnlyList<VersionRow> Versions, string Every, object? Form, [property: AsIs] string? OwnBy, [property: AsIs] DateTimeOffset? OwnUtc);

    public async Task<IActionResult> OnGetListAsync(CancellationToken ct)
    {
        var used = await db.Checks.GroupBy(c => c.Sensor).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var sensors = catalog.All.GroupBy(v => v.Package.Manifest.Id).Select(g =>
        {
            var active = catalog.ActiveOf(g.Key);
            var m = (active ?? g.First()).Package.Manifest;
            var own = active is null ? null : catalog.Starts.Own(m.Id);
            return new Row(m.Id, m.Name, m.Category, m.Description, m.Tags ?? [], m.IntervalSeconds, m.Platforms is { Count: > 0 } p ? string.Join(", ", p.Select(Platform)) : null, used.GetValueOrDefault(m.Id),
                [.. g.Select(v => new VersionRow(v.Stored?.Id, v.Version, v.Source, v.Stored?.AddedUtc, v.Stored?.AddedBy, v.Package.Zip.Length, v.Released, v == active, v.Fits ? null : v.Package.Manifest.MinServer, v.Package.Manifest.MinAgent, v.Stored?.TestDevices ?? []))],
                Checks.CheckService.Every(catalog.Starts.For(m).ToCheck(m)), active is null ? null : Checks.CheckViews.Sensor(checks, m), own?.UpdatedBy, own?.UpdatedUtc);
        });
        // Der Dialog für die Standardwerte ist derselbe wie für einen Check.
        return new JsonResult(new { sensors, lastUtc = source.LastCheckUtc, error = source.LastError, plans = new { version = catalog.PlansVersion, count = catalog.Plans.Count, fetched = catalog.PlansFetched } });
    }

    /// <summary>Eigene Standardwerte für neue Checks (ab 0.76.1).</summary>
    public async Task<IActionResult> OnPostStartAsync([FromForm] string sensor, [FromForm] string values, CancellationToken ct)
    {
        Checks.CheckService.Input? input;
        try { input = JsonSerializer.Deserialize<Checks.CheckService.Input>(values ?? "", JsonSerializerOptions.Web); } catch (JsonException) { input = null; }
        if (input is null || catalog.Find(sensor) is not { } m) return Fail("Diesen Sensor gibt es nicht mehr. Bitte die Seite neu laden.");
        var before = catalog.Starts.For(m).ToCheck(m);
        if (await catalog.Starts.SaveAsync(db, m, input, User.Identity?.Name ?? "", ct) is { } problem) return Fail(problem);
        await audit.WriteAsync("sensor.start", m.Name, string.Join(", ", checks.Compare(before, catalog.Starts.For(m).ToCheck(m)).Select(c => $"{c.What}: {c.From} → {c.To}")), ct);
        return Done($"Standardwerte für „{m.Name}“ gespeichert. Sie gelten für neue Checks.");
    }

    public async Task<IActionResult> OnPostStartResetAsync([FromForm] string sensor, CancellationToken ct)
    {
        if (catalog.Find(sensor) is not { } m) return Fail("Diesen Sensor gibt es nicht mehr. Bitte die Seite neu laden.");
        await catalog.Starts.ResetAsync(db, m.Id, ct);
        await audit.WriteAsync("sensor.start", m.Name, "zurückgesetzt", ct);
        return Done($"„{m.Name}“ beginnt wieder mit der Vorgabe des Sensors.");
    }

    private static string Platform(string key) => key switch { "windows" => "Windows", "linux" => "Linux", "macos" => "macOS", _ => key };

    /// <summary>Geräte zum Ausprobieren.</summary>
    public async Task<IActionResult> OnGetDevicesAsync(CancellationToken ct)
        => !await MayAsync(ct) ? Forbid() : new JsonResult((await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).OrderBy(a => a.Hostname).Select(a => new { a.Id, a.Hostname, a.AgentVersion, Customer = a.Site!.Customer!.Name }).ToListAsync(ct))
            .Where(a => Checks.CheckService.Supports(a.AgentVersion)).Select(a => new { a.Id, name = a.Hostname, customer = a.Customer, online = tracker.IsConnected(a.Id) }));

    public async Task<IActionResult> OnPostCheckAsync(CancellationToken ct)
    {
        if (!await MayAsync(ct)) return Forbid();
        try
        {
            var (found, plans) = await source.CheckAsync(ct);
            var news = plans is null ? "" : $"Neue Vorschau-Liste {plans} geholt. ";
            return Done(found.Count == 0 ? news + "Es gibt keine neueren Sensoren." : $"{news}Von GitHub geholt: {string.Join(", ", found)}. Die Geräte bekommen das erst nach deiner Freigabe.");
        }
        catch (SensorException ex) { return Fail(ex.Message); }
    }

    public async Task<IActionResult> OnPostUploadAsync(CancellationToken ct)
    {
        if (!await MayAsync(ct)) return Forbid();
        if (HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = SensorPackage.MaxBytes + 1024;
        try
        {
            var package = await catalog.AddAsync(db, await SensorSource.ReadAsync(Request.Body, ct), source.PublicKey, SensorPackageEntity.FromUpload, User.Identity?.Name, ct);
            var name = $"{package.Manifest.Name} {package.Manifest.Version}";
            await audit.WriteAsync("sensor.upload", name, $"SHA-256 {package.Sha256}", ct);
            return Done($"{name} hochgeladen. Die Geräte bekommen den Sensor erst nach deiner Freigabe.");
        }
        catch (SensorException ex)
        {
            await audit.WriteAsync("sensor.upload", "", "", CancellationToken.None, ex.Message);
            return Fail(ex.Message);
        }
    }

    public async Task<IActionResult> OnPostReleaseAsync(Guid version, bool release, CancellationToken ct)
    {
        if (!await MayAsync(ct)) return Forbid();
        if (await catalog.ReleaseAsync(db, version, release, source.PublicKey, User.Identity?.Name ?? "", ct) is not { } v) return Fail("Diese Version gibt es nicht mehr. Bitte die Seite neu laden.");
        var name = $"{v.Package.Manifest.Name} {v.Version}";
        await audit.WriteAsync(release ? "sensor.release" : "sensor.withdraw", name, ct: ct);
        return Done(release ? $"{name} ist freigegeben. Verbundene Geräte mit einem passenden Check bekommen ihn jetzt." : $"{name} ist zurückgezogen. Es gilt wieder die Version davor.");
    }

    public async Task<IActionResult> OnPostTestAsync(Guid version, Guid[] device, CancellationToken ct)
    {
        if (!await MayAsync(ct)) return Forbid();
        var devices = await db.Agents.AsNoTracking().Where(a => device.Contains(a.Id)).OrderBy(a => a.Hostname).Select(a => new { a.Id, a.Hostname }).ToListAsync(ct);
        if (await catalog.TestAsync(db, version, devices.Select(d => d.Id).ToList(), source.PublicKey, ct) is not { } v) return Fail("Diese Version lässt sich nicht testen. Bitte die Seite neu laden.");
        var name = $"{v.Package.Manifest.Name} {v.Version}";
        await audit.WriteAsync("sensor.test", name, devices.Count == 0 ? "keine Testgeräte mehr" : string.Join(", ", devices.Select(d => d.Hostname)), ct);
        return Done(devices.Count == 0 ? $"{name} geht an keine Testgeräte mehr." : devices.Count == 1 ? $"{name} geht jetzt an 1 Testgerät." : $"{name} geht jetzt an {devices.Count} Testgeräte.");
    }

    private static JsonResult Done(string message) => new(new { ok = true, message });
    private static JsonResult Fail(string message) => new(new { ok = false, message });
}
