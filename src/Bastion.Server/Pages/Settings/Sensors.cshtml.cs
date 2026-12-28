using System.Text.Json;
using Bastion.Sensors;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Sensors;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Sensoren mit ihren Versionen: suchen, hochladen, an Testgeräten ausprobieren und freigeben (ab 0.76.0).</summary>
[RequirePermission(Permissions.SettingsSensorsView, global: true, Change = Permissions.AgentsReleaseSensors)]
[HandlerPermission(Permissions.SettingsSensors, "Start", "StartReset", "StartDelay")]
[HandlerPermission(Permissions.AgentsReleaseSensorcheck, "Check")]
public sealed class SensorsModel(BastionDbContext db, SensorCatalog catalog, SensorSource source, SensorUpdates updates, ServerSensors servers, Bastion.Server.Updates.AgentSource agents, UserAccess userAccess, Checks.CheckService checks, AgentConnectionTracker tracker, Checks.StartDelay delay, AuditLog audit) : PageModel
{
    public bool CanRelease { get; private set; }
    /// <summary>Minuten, siehe <see cref="Checks.StartDelay"/>.</summary>
    public int StartMinutes => delay.Minutes;
    public UpdateCards Cards { get; private set; } = null!;
    public IReadOnlyList<DeviceRow> Devices { get; private set; } = [];
    public int Current => Devices.Count(d => d.Target is null);
    [TempData] public string? Message { get; set; }
    [TempData] public bool MessageBad { get; set; }

    /// <summary>Ein Gerät mit einem Sensor, den es braucht.</summary>
    /// <param name="Installed">null = der Agent hat noch nichts gemeldet.</param>
    /// <param name="Target">Diese Fassung bekommt es gerade.</param>
    /// <param name="Planned">Auf diese wartet es laut Reihenfolge.</param>
    public sealed record DeviceRow(Guid Id, string Name, string? Customer, string Platform, string SensorId, string Sensor, string? Installed, string? Target, bool Test, string Style, string State, string? Hint, string? Planned, Guid? PlannedId);

    public async Task OnGetAsync(CancellationToken ct)
    {
        CanRelease = await MayAsync(ct);
        await LoadDevicesAsync(ct);
        var order = updates.Settings.Order;
        var (stages, others, rules) = await UpdateCards.StagesAsync(db, order, "sensors", [.. (await db.Agents.AsNoTracking().Select(a => a.Id).ToListAsync(ct)).Select(updates.Schedule.RuleOf)], ct);
        var next = string.Join(", ", updates.Next().Select(v => v.Label));
        Cards = new(UpdateCards.Sensors, CanRelease, order, updates.Schedule.IsActive, next.Length == 0 ? null : next, stages, others, rules, updates.Settings.Enabled, updates.Settings.IntervalHours, agents.Settings, source.LastError, source.LastCheckUtc);
    }

    private async Task LoadDevicesAsync(CancellationToken ct)
    {
        var used = await checks.SensorsAsync(db, ct);
        var states = (await db.DeviceSensors.AsNoTracking().ToListAsync(ct)).ToDictionary(s => (s.AgentId, s.Sensor));
        var devices = await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).OrderBy(a => a.Hostname)
            .Select(a => new { a.Id, a.Hostname, Customer = a.Site == null ? null : a.Site.Customer!.Name, a.OsPlatform, a.Architecture, a.AgentRid, a.AgentVersion }).ToListAsync(ct);
        Devices = [.. devices.SelectMany(d => (used.GetValueOrDefault(d.Id) ?? []).Select(sensor =>
        {
            // Was der Server selbst auswertet, bekommt kein Gerät.
            if (catalog.ActiveOf(sensor, d.Id) is not { Package.Manifest.Server: false } wanted) return null;
            var (state, online) = (states.GetValueOrDefault((d.Id, sensor)), tracker.IsConnected(d.Id));
            var platform = AgentPackageCatalog.FindPlatform(AgentPackageCatalog.RidOf(d.OsPlatform, d.Architecture, d.AgentRid));
            var planned = catalog.PlannedFor(sensor, d.Id);
            var target = state?.Version == wanted.Version ? null : wanted.Version;
            var (style, text, hint) = Show(state, wanted, planned?.Wait, d.AgentVersion, online);
            return new DeviceRow(d.Id, d.Hostname, d.Customer, platform is null ? d.OsPlatform : $"{platform.Name} {platform.Architecture}", sensor, wanted.Package.Manifest.Name, state?.Version, target, wanted is { Released: false }, style, text, hint,
                planned?.Version.Version, planned?.Version.Stored?.Id);
        }).OfType<DeviceRow>()).OrderByDescending(d => d.Test).ThenByDescending(d => d.Style == "bad").ThenByDescending(d => d.Style == "warn").ThenByDescending(d => d.Planned is not null)];
    }

    private static (string Style, string State, string? Hint) Show(DeviceSensorEntity? state, SensorVersion wanted, Bastion.Server.Updates.AgentWait? wait, string? agent, bool online)
    {
        if (!AgentFeatures.Supports(agent, wanted.Package.Manifest.MinAgent)) return ("warn", "Agent zu alt", $"Dafür braucht das Gerät mindestens Agent {wanted.Package.Manifest.MinAgent}.");
        if (state?.FailedVersion == wanted.Version) return ("bad", "Fehlgeschlagen", state.Error);
        if (wait is not null) return (wait.Reason == Bastion.Server.Updates.AgentWaitReason.Failed ? "warn" : "", wait.Reason == Bastion.Server.Updates.AgentWaitReason.Failed ? "Angehalten" : "Geplant", UpdateCards.Explain(wait));
        if (state?.Version == wanted.Version) return ("ok", "Aktuell", null);
        // Am Sensor liegt es nicht, deshalb hält das die Verteilung an die übrigen Geräte nicht auf.
        if (state?.Note is { } note) return ("warn", state.Version is null ? "Nicht verfügbar" : "Eingebaute Version", note);
        if (!AgentFeatures.Supports(agent, AgentFeatures.SensorStateMinVersion)) return ("", "Unbekannt", $"Ihre Version melden Geräte ab Agent {AgentFeatures.SensorStateMinVersion}.");
        return online ? ("info", "Wird verteilt", null) : ("", "Wartet auf Verbindung", null);
    }

    private async Task<bool> MayAsync(CancellationToken ct) => (await userAccess.GetAsync(ct)).HasGlobal(Permissions.AgentsReleaseSensors);

    public sealed record VersionRow(Guid? Id, [property: AsIs] string Version, string Source, [property: AsIs] DateTimeOffset? AddedUtc, [property: AsIs] string? AddedBy, long Size, bool Released, bool Active, [property: AsIs] string? NeedsServer, [property: AsIs] string MinAgent, IReadOnlyList<Guid> Test, int Installed, int Waiting, bool Withdrawn);
    public sealed record Row([property: AsIs] string Id, string Name, string Category, string Description, IReadOnlyList<string> Tags, int IntervalSeconds, string? Platforms, int Checks, IReadOnlyList<VersionRow> Versions, string Every, object? Form, [property: AsIs] string? OwnBy, [property: AsIs] DateTimeOffset? OwnUtc, bool Server);

    public async Task<IActionResult> OnGetListAsync(CancellationToken ct)
    {
        var used = await db.Checks.GroupBy(c => c.Sensor).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        await LoadDevicesAsync(ct);
        var (installed, waiting) = (Devices.Where(d => d.Installed is not null).CountBy(d => (d.SensorId, d.Installed!)).ToDictionary(), Devices.Where(d => d.Planned is not null).CountBy(d => (d.SensorId, d.Planned!)).ToDictionary());
        var sensors = catalog.All.GroupBy(v => v.Package.Manifest.Id).Select(g =>
        {
            var active = catalog.ActiveOf(g.Key);
            var m = (active ?? g.First()).Package.Manifest;
            var own = active is null ? null : catalog.Starts.Own(m.Id);
            return new Row(m.Id, m.Name, m.Category, m.Description, m.Tags ?? [], m.IntervalSeconds, m.Platforms is { Count: > 0 } p ? string.Join(", ", p.Select(Platform)) : null, used.GetValueOrDefault(m.Id),
                [.. g.Select(v => new VersionRow(v.Stored?.Id, v.Version, v.Source, v.Stored?.AddedUtc, v.Stored?.AddedBy, v.Package.Zip.Length, v.Released, v == active, v.Fits ? null : v.Package.Manifest.MinServer, v.Package.Manifest.MinAgent, v.Stored?.TestDevices ?? [],
                    installed.GetValueOrDefault((m.Id, v.Version)), waiting.GetValueOrDefault((m.Id, v.Version)), v.Stored?.WithdrawnUtc is not null))],
                Checks.CheckService.Every(catalog.Starts.For(m).ToCheck(m)), active is null ? null : Checks.CheckViews.Sensor(checks, m), own?.UpdatedBy, own?.UpdatedUtc, m.Server);
        });
        // Der Dialog für die Standardwerte ist derselbe wie für einen Check.
        return new JsonResult(new { sensors, ordered = updates.Schedule.IsActive, plans = new { version = catalog.PlansVersion, count = catalog.Plans.Count, fetched = catalog.PlansFetched } });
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

    /// <summary>Wie lange Checks nach dem Start eines Geräts warten (ab 0.97.2).</summary>
    public async Task<IActionResult> OnPostStartDelayAsync(int minutes, CancellationToken ct)
    {
        if (!Checks.StartDelay.IsValid(minutes)) return Back($"Bitte eine Wartezeit bis {Checks.StartDelay.Max} Minuten angeben.", bad: true);
        var old = delay.Minutes;
        if (minutes != old)
        {
            await delay.SaveAsync(db, minutes, ct);
            await audit.WriteAsync("settings.monitoring", null, $"Checks nach dem Gerätestart: {Checks.StartDelay.Text(old)} → {Checks.StartDelay.Text(minutes)}", ct);
            // Gerade gestartete Geräte sofort danach richten.
            await checks.RefreshAsync(db, db.Agents, ct);
        }
        return Back("Einstellungen gespeichert.");
    }

    private static string Platform(string key) => key switch { "windows" => "Windows", "linux" => "Linux", "macos" => "macOS", _ => key };

    /// <summary>Geräte zum Ausprobieren.</summary>
    public async Task<IActionResult> OnGetDevicesAsync(CancellationToken ct)
        => !await MayAsync(ct) ? Forbid() : new JsonResult((await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).OrderBy(a => a.Hostname).Select(a => new { a.Id, a.Hostname, a.AgentVersion, a.SmallJson, Customer = a.Site!.Customer!.Name }).ToListAsync(ct))
            .Where(a => Checks.CheckService.Supports(a.AgentVersion) && SmallAgents.Measures(a.SmallJson)).Select(a => new { a.Id, name = a.Hostname, customer = a.Customer, online = tracker.IsConnected(a.Id) }));

    // Automatik, Reihenfolge und Paketquelle: dieselben Karten wie bei „Agent-Version“ (ab 0.78.0), gespeichert wird getrennt.

    public async Task<IActionResult> OnPostCheckAsync(CancellationToken ct)
    {
        if (!await MayAsync(ct)) return Forbid();
        try
        {
            var r = await source.CheckAsync(ct);
            var news = r.Plans is null ? "" : $"Neue Vorschau-Liste {r.Plans} geholt. ";
            return Back(r.Released.Count > 0 ? $"{news}Von GitHub geholt und freigegeben: {string.Join(", ", r.Released)}."
                : r.Sensors.Count == 0 ? news + "Es gibt keine neueren Sensoren." : $"{news}Von GitHub geholt: {string.Join(", ", r.Sensors)}. Die Geräte bekommen das erst nach deiner Freigabe.");
        }
        catch (SensorException ex) { return Back(ex.Message, bad: true); }
    }

    public async Task<IActionResult> OnPostAutomaticAsync(bool automatic, CancellationToken ct)
    {
        if (!await MayAsync(ct)) return Forbid();
        var order = updates.Settings.Order;
        if (automatic == order.Automatic) return RedirectToPage();
        await updates.SaveAsync(db, updates.Settings with { Rollout = order with { Automatic = automatic, Decided = true } }, ct);
        await audit.WriteAsync("sensor.auto", null, automatic ? "ein" : "aus", ct);
        if (!automatic) return Back("Neue Sensoren und Versionen warten wieder auf deine Freigabe.");
        var released = await updates.ApplyAsync(db, audit, ct);
        return Back("Neue Sensoren und Versionen verteilen sich ab jetzt von selbst." + (released.Count == 0 ? "" : $" Damit freigegeben: {string.Join(", ", released)}."));
    }

    public async Task<IActionResult> OnPostStagesAsync(string[]? rule, int[]? days, string[]? from, string[]? to, bool hold, CancellationToken ct)
    {
        if (!await MayAsync(ct)) return Forbid();
        var (order, text, problem) = await UpdateCards.ReadStagesAsync(db, updates.Settings.Order, rule, days, from, to, hold, ct);
        if (order is null) return Back(problem!, bad: true);
        await updates.SaveAsync(db, updates.Settings with { Rollout = order }, ct);
        await audit.WriteAsync("sensor.stages", null, text, ct);
        return Back("Reihenfolge gespeichert. Geräte, die jetzt dran sind, bekommen ihr Update innerhalb einer Minute.");
    }

    public async Task<IActionResult> OnPostSourceAsync(bool enabled, string? repository, string? publicKey, int interval, CancellationToken ct)
    {
        if (!await MayAsync(ct)) return Forbid();
        var before = agents.Settings;
        var (next, problem) = UpdateCards.ReadSource(before, repository, publicKey, interval);
        if (next is null) return Back(problem!, bad: true);
        await updates.SaveAsync(db, updates.Settings with { Enabled = enabled, IntervalHours = interval, Skip = next.Repository == before.Repository ? updates.Settings.Skip : null }, ct);
        if (next != before)
        {
            await agents.SaveAsync(db, next, ct);
            await catalog.LoadAsync(db, next.PublicKey, ct);
        }
        await audit.WriteAsync("sensor.source", null, UpdateCards.SourceText(enabled, interval, before, next), ct);
        return Back("Paketquelle gespeichert.");
    }

    /// <summary>„Jetzt“: ein wartendes Gerät oder alle, die auf diese Fassung warten. „Nur von Hand“ bleibt bei „alle“ außen vor.</summary>
    public async Task<IActionResult> OnPostNowAsync(Guid version, Guid? agent, CancellationToken ct)
    {
        if (!await MayAsync(ct)) return Forbid();
        if (catalog.All.FirstOrDefault(v => v.Stored?.Id == version && v.Released) is not { } v) return Back("Diese Version ist nicht mehr freigegeben.", bad: true);
        var devices = (await db.Agents.AsNoTracking().Where(a => agent == null || a.Id == agent).OrderBy(a => a.Hostname).Select(a => new { a.Id, a.Hostname }).ToListAsync(ct))
            .Where(a => catalog.PlannedFor(v.Package.Manifest.Id, a.Id) is { } plan && plan.Version.Stored?.Id == version && (agent is not null || plan.Wait.Reason != Bastion.Server.Updates.AgentWaitReason.Manual)).ToList();
        if (devices.Count == 0) return Back($"Auf {v.Label} wartet kein passendes Gerät mehr.");
        await catalog.NowAsync(db, version, [.. devices.Select(d => d.Id)], source.PublicKey, ct);
        await audit.WriteAsync("sensor.now", v.Label, string.Join(", ", devices.Select(d => d.Hostname)), ct);
        return Back(devices.Count == 1 ? $"„{devices[0].Hostname}“ bekommt {v.Label} jetzt." : $"{devices.Count} Geräte bekommen {v.Label} jetzt.");
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid version, CancellationToken ct)
    {
        if (!await MayAsync(ct)) return Forbid();
        if (await catalog.DeleteAsync(db, version, source.PublicKey, ct) is not { } v) return Fail("Diese Version gibt es nicht mehr oder sie ist freigegeben. Bitte die Seite neu laden.");
        // Sonst holt die nächste Suche sie gleich wieder.
        if (v.Source == SensorPackageEntity.FromGitHub) await updates.SaveAsync(db, updates.Settings with { Skip = [.. (updates.Settings.Skip ?? []).Append(SensorSchedule.Key(v.Package.Manifest.Id, v.Version)).Distinct().TakeLast(200)] }, ct);
        await audit.WriteAsync("sensor.delete", v.Label, ct: ct);
        return Done($"{v.Label} gelöscht.");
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
            return Done(package.Manifest.Server ? $"{name} hochgeladen. Bastion misst erst nach deiner Freigabe damit." : $"{name} hochgeladen. Die Geräte bekommen den Sensor erst nach deiner Freigabe.");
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
        if (release && v.Package.Manifest.Server && servers.Has(v.Package.Manifest.Id))
        {
            // Lädt sie gleich, damit ein Fehler nicht erst beim nächsten Messen auffällt.
            try
            {
                var now = servers.For(v.Package.Manifest.Id).Manifest.Version;
                if (Bastion.Shared.Contracts.UpdateSignature.CompareVersions(now, v.Version) < 0) return Fail($"{name} lässt sich nicht laden. Es gilt weiter {now}. Zieh sie zurück und warte auf eine neue Version.");
            }
            catch (SensorException ex) { return Fail(ex.Message); }
        }
        if (v.Package.Manifest.Server) return Done(release ? $"{name} ist freigegeben. Bastion misst ab jetzt damit." : $"{name} ist zurückgezogen. Es gilt wieder die Version davor.");
        return Done(release ? updates.Schedule.IsActive ? $"{name} ist freigegeben und geht in der eingestellten Reihenfolge an die Geräte." : $"{name} ist freigegeben. Verbundene Geräte mit einem passenden Check bekommen ihn jetzt." : $"{name} ist zurückgezogen. Es gilt wieder die Version davor.");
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

    private RedirectToPageResult Back(string message, bool bad = false)
    {
        (Message, MessageBad) = (message, bad);
        return RedirectToPage();
    }

    private static JsonResult Done(string message) => new(new { ok = true, message });
    private static JsonResult Fail(string message) => new(new { ok = false, message });
}
