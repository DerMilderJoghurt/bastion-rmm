using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages;

/// <summary>
/// Ausstehende Software-Updates (ab 0.42.0): Programme aus winget, Homebrew, Erweiterungen, Snap, Flatpak und Microsoft AutoUpdate sowie Office mit neuerer Version, über alle Geräte,
/// die der Benutzer sehen darf. Die Liste kommt aus dem letzten Inventar der Geräte; installiert wird live über den Agent.
/// Windows- und Linux-System-Updates gehören nicht dazu.
/// </summary>
public sealed partial class SoftwareUpdatesModel(BastionDbContext db, AgentConnectionTracker tracker, IOptions<BastionOptions> options,
    UserAccess userAccess, AgentActionService actions, AuditLog audit, Updates.ExtensionCatalog extensions, Queue.ActionQueue queue) : PageModel
{
    public const int MaxDevicesPerRun = 200;
    public Updates.ExtensionCatalog Extensions => extensions;

    public IReadOnlyList<SoftwareUpdateList.Program> Programs { get; private set; } = [];
    public IReadOnlyList<(Guid Id, string Name)> CustomerList { get; private set; } = [];
    public int DeviceCount { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.SoftwareView)) return Forbid();
        var list = await SoftwareUpdateList.LoadAsync(db, tracker, access, options.Value.OfflineAfter, null, HttpContext.RequestServices.GetRequiredService<Bastion.Server.Packages.PackageGuard>(), ct);
        Programs = list.Programs;
        CustomerList = list.Customers;
        DeviceCount = list.DeviceCount;
        return Page();
    }

    [GeneratedRegex(@"^([a-z][a-z0-9]{1,15}):[A-Za-z0-9][A-Za-z0-9._+\-@/]{0,127}$")]
    private static partial Regex PackagePattern();

    private bool IsPackage(string? package) => package is not null && PackagePattern().Match(package) is { Success: true } m
        && (m.Groups[1].Value is "winget" or "brew" or "cask" or "snap" or "flatpak" or "mau" or "office" || extensions.IsSource(m.Groups[1].Value));

    public sealed record RunResult(Guid Id, string Name, bool Ok, string Message, string? JobId = null);

    /// <summary>Startet die Aktualisierung eines Programms auf den gewählten Geräten (nur online und mit Recht software.install).</summary>
    public async Task<IActionResult> OnPostUpgradeAsync(string? package, string? name, string? ids, CancellationToken ct)
    {
        if (package is null || !IsPackage(package)) return BadRequest();
        var wanted = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().ToList();
        if (wanted.Count == 0 || wanted.Count > MaxDevicesPerRun) return BadRequest();
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.SoftwareInstallUpgrade)) return Forbid();
        var label = (name ?? "").Trim();
        if (label.Length > 120 || label.Any(char.IsControl)) label = "";
        var targets = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.SoftwareInstallUpgrade)
            .Where(a => wanted.Contains(a.Id) && a.RemovalRequestedUtc == null)
            .ToListAsync(ct);
        var user = User.Identity?.Name ?? "unbekannt";
        var args = new Dictionary<string, string> { ["op"] = "appupgrade", ["id"] = package, ["name"] = label };
        var details = $"{(label.Length > 0 ? label : package)} ({package}), über „Ausstehende Software-Updates“";
        // Was offline ist, holt es nach (ab 0.70.4).
        var away = targets.Where(t => !tracker.IsConnected(t.Id)).ToList();
        var queued = new List<RunResult>();
        foreach (var t in away)
        {
            var r = await queue.AddAsync(db, audit, t, Permissions.SoftwareInstallUpgrade, AgentActions.UpdateAction, args, "apps.appupgrade", details, userAccess, ct);
            queued.Add(new(t.Id, t.Hostname, r.Ok, r.Message));
        }
        var results = await Task.WhenAll(targets.Except(away).Select(async t =>
        {
            try
            {
                var r = await actions.RunAsync(t.Id, AgentActions.UpdateAction, args, user, ct);
                return new RunResult(t.Id, t.Hostname, r.Ok, r.Message, r.JobId());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return new RunResult(t.Id, t.Hostname, false, "Agent hat nicht geantwortet.");
            }
        }));
        var packages = HttpContext.RequestServices.GetRequiredService<Packages.PackageService>();
        foreach (var r in results)
        {
            await audit.WriteAsync("apps.appupgrade", AuditTarget.Device(r.Id, r.Name), details, ct, r.Ok ? null : r.Message, r.JobId);
            await packages.RecordAsync(db, audit, r.Id, AgentActions.UpdateAction, args, user, r.JobId, ct);
        }
        var missing = wanted.Count - targets.Count;
        return new JsonResult(new
        {
            started = results.Count(r => r.Ok), waiting = queued.Count(r => r.Ok),
            runs = results.Select(r => new { r.Id, r.Name, r.Ok, r.Message, job = r.JobId }),
            failed = results.Concat(queued).Where(r => !r.Ok).Select(r => new { r.Id, r.Name, r.Message }),
            denied = missing,
        });
    }

    public sealed record JobProgress(Guid Id, string Status, string? Message = null, string? Output = null, DateTimeOffset? StartedUtc = null, DateTimeOffset? FinishedUtc = null);

    /// <summary>
    /// Fortschritt gestarteter Aktualisierungen (ab 0.58.0), live von den Geräten. jobs = „Gerät:Auftrag“, durch Komma getrennt;
    /// ohne Auftragsnummer (Agents vor 0.46.0) zählt der jüngste Auftrag für dieses Paket.
    /// </summary>
    public async Task<IActionResult> OnGetProgressAsync(string? package, string? jobs, CancellationToken ct)
    {
        if (package is null || !IsPackage(package)) return BadRequest();
        var wanted = new Dictionary<Guid, string>();
        foreach (var part in (jobs ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = part.Split(':', 2);
            if (Guid.TryParse(f[0], out var g) && (f.Length == 1 || f[1].Length <= 64)) wanted[g] = f.ElementAtOrDefault(1) ?? "";
        }
        if (wanted.Count is 0 or > MaxDevicesPerRun) return BadRequest();
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.SoftwareView)) return Forbid();
        var ids = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.SoftwareView)
            .Where(a => wanted.Keys.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct);
        // Der Agent hebt nur die letzten Aufträge auf und vergisst sie beim Neustart; das Ergebnis steht dann noch im Activity Feed.
        var jobIds = wanted.Values.Where(j => j.Length > 0).ToList();
        var known = (await db.AuditLog.AsNoTracking().Where(a => a.JobId != null && jobIds.Contains(a.JobId) && a.AgentId != null && ids.Contains(a.AgentId.Value) && a.Success != null)
            .Select(a => new { Agent = a.AgentId!.Value, a.JobId, a.Success, a.Error }).ToListAsync(ct))
            .GroupBy(a => (a.Agent, a.JobId!)).ToDictionary(g => g.Key, g => g.First());
        var user = User.Identity?.Name ?? "unbekannt";
        var name = package.Split(':', 2)[1];
        var result = await Task.WhenAll(ids.Select(async id =>
        {
            var job = wanted[id];
            var stored = known.GetValueOrDefault((id, job)) is { } k ? new JobProgress(id, k.Success == true ? "ok" : "failed", k.Success == true ? null : k.Error) : null;
            if (!tracker.IsConnected(id)) return stored ?? new JobProgress(id, "offline");
            try
            {
                var r = await actions.RunAsync(id, AgentActions.Updates, new Dictionary<string, string> { ["apps"] = "1", ["jobs"] = "1" }, user, ct);
                return (r.Ok ? FindJob(r.Output, job, name, id) : null) ?? stored ?? new JobProgress(id, "unknown");
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { return stored ?? new JobProgress(id, "offline"); }
        }));
        return new JsonResult(result);
    }

    internal static JobProgress? FindJob(string? state, string job, string package, Guid id)
    {
        if (string.IsNullOrEmpty(state)) return null;
        try
        {
            var list = System.Text.Json.JsonSerializer.Deserialize<UpdateStateDto>(state, System.Text.Json.JsonSerializerOptions.Web)?.Installs ?? [];
            var hit = job.Length > 0 ? list.FirstOrDefault(j => j.Id == job)
                : list.Where(j => j.Op == "appupgrade" && string.Equals(j.Package, package, StringComparison.OrdinalIgnoreCase)).MaxBy(j => j.StartedUtc);
            return hit is null ? null : new JobProgress(id, hit.Status, hit.Message ?? (hit.Status == "queued" && (hit.Wait is not null || hit.Place > 0) ? Updates.InstallQueues.Text(hit) : hit.Wait), hit.Output, hit.StartedUtc, hit.FinishedUtc);
        }
        catch (System.Text.Json.JsonException) { return null; }
    }
}
