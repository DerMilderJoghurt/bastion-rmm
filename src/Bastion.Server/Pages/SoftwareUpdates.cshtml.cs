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

    public IReadOnlyList<SoftwareUpdateList.Program> Programs { get; private set; } = [];
    public IReadOnlyList<(Guid Id, string Name)> CustomerList { get; private set; } = [];
    public int DeviceCount { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.SoftwareView)) return Forbid();
        var list = await SoftwareUpdateList.LoadAsync(db, tracker, access, options.Value.OfflineAfter, null, ct);
        Programs = list.Programs;
        CustomerList = list.Customers;
        DeviceCount = list.DeviceCount;
        return Page();
    }

    [GeneratedRegex(@"^(winget|choco|brew|cask):[A-Za-z0-9][A-Za-z0-9._+\-@/]{0,127}$")]
    private static partial Regex PackagePattern();

    public sealed record RunResult(Guid Id, string Name, bool Ok, string Message, string? JobId = null);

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
                return new RunResult(t.Id, t.Hostname, r.Ok, r.Message, r.JobId());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return new RunResult(t.Id, t.Hostname, false, "Agent hat nicht geantwortet.");
            }
        }));
        foreach (var r in results)
            await audit.WriteAsync("apps.appupgrade", AuditTarget.Device(r.Id, r.Name), $"{(label.Length > 0 ? label : package)} ({package}), über „Ausstehende Software-Updates“", ct, r.Ok ? null : r.Message, r.JobId);
        var missing = wanted.Count - targets.Count;
        return new JsonResult(new
        {
            started = results.Count(r => r.Ok),
            failed = results.Where(r => !r.Ok).Select(r => new { r.Id, r.Name, r.Message }),
            denied = missing,
        });
    }
}
