using System.Text.Json;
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
/// Ausstehende Software-Updates (ab 0.42.0): Programme aus winget, Chocolatey und Homebrew mit neuerer Version, über alle Geräte,
/// die der Benutzer sehen darf. Die Liste kommt aus dem letzten Inventar der Geräte; installiert wird live über den Agent.
/// Windows- und Linux-System-Updates gehören nicht dazu.
/// </summary>
public sealed partial class SoftwareUpdatesModel(BastionDbContext db, AgentConnectionTracker tracker, IOptions<BastionOptions> options,
    UserAccess userAccess, AgentActionService actions, AuditLog audit) : PageModel
{
    public const int MaxDevicesPerRun = 200;

    public sealed record DeviceHit(Guid Id, string Name, string? Customer, Guid? CustomerId, string? Site, string Version, string Available, bool Online, bool CanInstall);
    public sealed record Program(string Package, string Name, string Id, string Source, int Customers, IReadOnlyList<DeviceHit> Devices);

    public IReadOnlyList<Program> Programs { get; private set; } = [];
    public IReadOnlyList<(Guid Id, string Name)> CustomerList { get; private set; } = [];
    public int DeviceCount { get; private set; }

    public static string SourceLabel(string source) => source switch
    {
        "winget" => "winget", "choco" => "Chocolatey", "brew" => "Homebrew", "cask" => "Homebrew (Apps)", _ => source,
    };

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.SoftwareView)) return Forbid();
        var cutoff = DateTimeOffset.UtcNow - options.Value.OfflineAfter;
        var installIds = access.CustomerIds(Permissions.SoftwareInstall);
        var agents = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.SoftwareView)
            .Where(a => a.RemovalRequestedUtc == null && a.HealthJson != null)
            .Select(a => new
            {
                a.Id, a.Hostname, a.HealthJson, a.LastSeenUtc,
                Site = a.Site != null ? a.Site.Name : null,
                CustomerId = a.Site != null ? (Guid?)a.Site.CustomerId : null,
                Customer = a.Site != null ? a.Site.Customer!.Name : null,
            })
            .ToListAsync(ct);
        var byPackage = new Dictionary<string, (AppVersionDto App, List<DeviceHit> Hits)>(StringComparer.OrdinalIgnoreCase);
        var devices = new HashSet<Guid>();
        foreach (var a in agents)
        {
            var list = ParseList(a.HealthJson);
            if (list is not { Count: > 0 }) continue;
            var online = tracker.IsConnected(a.Id) && a.LastSeenUtc >= cutoff;
            var canInstall = installIds is null || (a.CustomerId is { } c && installIds.Contains(c));
            foreach (var app in list)
            {
                if (string.IsNullOrEmpty(app.Id) || string.IsNullOrEmpty(app.Available)) continue;
                var key = app.Source + ":" + app.Id;
                if (!byPackage.TryGetValue(key, out var entry)) byPackage[key] = entry = (app, []);
                entry.Hits.Add(new DeviceHit(a.Id, a.Hostname, a.Customer, a.CustomerId, a.Site, app.Version, app.Available!, online, canInstall));
                devices.Add(a.Id);
            }
        }
        DeviceCount = devices.Count;
        Programs = byPackage.Select(kv => new Program(kv.Key, kv.Value.App.Name, kv.Value.App.Id, kv.Value.App.Source,
                kv.Value.Hits.Select(h => h.CustomerId).Where(c => c is not null).Distinct().Count(),
                kv.Value.Hits.OrderBy(h => h.Customer ?? "\uffff", StringComparer.OrdinalIgnoreCase).ThenBy(h => h.Name, StringComparer.OrdinalIgnoreCase).ToList()))
            .OrderByDescending(p => p.Devices.Count).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        CustomerList = agents.Where(a => a.CustomerId is not null && devices.Contains(a.Id))
            .Select(a => (a.CustomerId!.Value, a.Customer ?? "")).Distinct()
            .OrderBy(c => c.Item2, StringComparer.OrdinalIgnoreCase).ToList();
        return Page();
    }

    private static IReadOnlyList<AppVersionDto>? ParseList(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<AgentHealthDto>(json, JsonSerializerOptions.Web)?.AppUpdateList; }
        catch (JsonException) { return null; }
    }

    [GeneratedRegex(@"^(winget|choco|brew|cask):[A-Za-z0-9][A-Za-z0-9._+\-@/]{0,127}$")]
    private static partial Regex PackagePattern();

    public sealed record RunResult(Guid Id, string Name, bool Ok, string Message);

    /// <summary>Startet die Aktualisierung eines Programms auf den gewählten Geräten (nur online und mit Recht software.install).</summary>
    public async Task<IActionResult> OnPostUpgradeAsync(string? package, string? name, string? ids, CancellationToken ct)
    {
        if (package is null || !PackagePattern().IsMatch(package)) return BadRequest();
        var wanted = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().ToList();
        if (wanted.Count == 0 || wanted.Count > MaxDevicesPerRun) return BadRequest();
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.SoftwareInstall)) return Forbid();
        var label = (name ?? "").Trim();
        if (label.Length > 120 || label.Any(char.IsControl)) label = "";
        var targets = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.SoftwareInstall)
            .Where(a => wanted.Contains(a.Id) && a.RemovalRequestedUtc == null)
            .Select(a => new { a.Id, a.Hostname }).ToListAsync(ct);
        var user = User.Identity?.Name ?? "unbekannt";
        var args = new Dictionary<string, string> { ["op"] = "appupgrade", ["id"] = package, ["name"] = label };
        var results = await Task.WhenAll(targets.Select(async t =>
        {
            if (!tracker.IsConnected(t.Id)) return new RunResult(t.Id, t.Hostname, false, "Gerät ist offline.");
            try
            {
                var r = await actions.RunAsync(t.Id, AgentActions.UpdateAction, args, user, ct);
                return new RunResult(t.Id, t.Hostname, r.Ok, r.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return new RunResult(t.Id, t.Hostname, false, "Agent hat nicht geantwortet.");
            }
        }));
        foreach (var r in results)
            await audit.WriteAsync("apps.appupgrade", r.Name, $"{(label.Length > 0 ? label : package)} ({package}), über „Ausstehende Software-Updates“" + (r.Ok ? "" : " – " + r.Message), ct);
        var missing = wanted.Count - targets.Count;
        return new JsonResult(new
        {
            started = results.Count(r => r.Ok),
            failed = results.Where(r => !r.Ok).Select(r => new { r.Id, r.Name, r.Message }),
            denied = missing,
        });
    }
}
