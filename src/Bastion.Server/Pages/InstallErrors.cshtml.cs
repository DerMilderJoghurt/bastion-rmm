using System.Text;
using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Queue;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages;

/// <summary>
/// Installationsfehler (ab 0.76.1): Was bei Installationen, Aktualisierungen und Deinstallationen über Bastion schiefging, über alle Geräte, nach Programm, Ursache oder Gerät.
/// Dazu die Ursache in Worten und das Protokoll des Installationsprogramms.
/// </summary>
public sealed partial class InstallErrorsModel(BastionDbContext db, AgentConnectionTracker tracker, UserAccess userAccess, DeviceActions deviceActions, Updates.ExtensionCatalog extensions, Updates.InstallQueues installs, Packages.PackageService packages, OwnPackages.OwnOrders own, AuditLog audit) : PageModel
{
    public const int MaxRows = 3000;

    public sealed record Row(Guid Id, Guid Agent, [property: AsIs] string Device, [property: AsIs] string? Customer, Guid? CustomerId, [property: AsIs] string? Site, bool Online, DateTimeOffset At, string Action, string Key,
        string Title, string Source, string SourceName, [property: AsIs] string? Version, string? Code, string? Inner, string CauseKey, string Cause, string? Advice, [property: AsIs] string? Detail, string? Message,
        bool AsUser, bool Log, DateTimeOffset? Fixed, bool Retry, string? Queue, [property: AsIs] string? Package);
    public sealed record View(IReadOnlyList<Row> Rows, IReadOnlyList<object> Customers, bool More);

    public View Data { get; private set; } = new([], [], false);

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.SoftwareViewErrors)) return Forbid();
        Data = await LoadAsync(access, null, ct);
        return Page();
    }

    public async Task<IActionResult> OnGetDataAsync(Guid? agent, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        return access.HasAny(Permissions.SoftwareViewErrors) ? new JsonResult(await LoadAsync(access, agent, ct)) : Forbid();
    }

    private IQueryable<InstallFailureEntity> Visible(EffectiveAccess access, Guid? agent)
    {
        var devices = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.SoftwareViewErrors).Where(a => a.RemovalRequestedUtc == null).Select(a => a.Id);
        return db.InstallFailures.AsNoTracking().Where(f => (agent == null || f.AgentId == agent) && devices.Contains(f.AgentId));
    }

    private async Task<View> LoadAsync(EffectiveAccess access, Guid? agent, CancellationToken ct)
    {
        var rows = await RowsAsync(access, Visible(access, agent).OrderBy(f => f.FixedUtc != null).ThenByDescending(f => f.AtUtc).Take(MaxRows + 1), ct);
        var customers = rows.Where(r => r.CustomerId is not null).Select(r => (Id: r.CustomerId!.Value, Name: r.Customer ?? "")).Distinct().OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c => (object)new { c.Id, c.Name }).ToList();
        return new(rows.Take(MaxRows).ToList(), customers, rows.Count > MaxRows);
    }

    private async Task<List<Row>> RowsAsync(EffectiveAccess access, IQueryable<InstallFailureEntity> query, CancellationToken ct)
    {
        var found = await (from f in query
                           join a in db.Agents.AsNoTracking() on f.AgentId equals a.Id
                           select new
                           {
                               f.Id, f.AgentId, a.Hostname, Customer = a.Site != null ? a.Site.Customer!.Name : null, CustomerId = a.Site != null ? (Guid?)a.Site.CustomerId : null, Site = a.Site != null ? a.Site.Name : null,
                               f.AtUtc, f.Action, f.Key, f.Title, f.Source, f.Version, f.Code, f.Inner, f.Cause, f.Detail, f.Message, f.AsUser, f.Custom, Log = f.Log != null, f.FixedUtc,
                           }).ToListAsync(ct);
        return found.OrderBy(f => f.FixedUtc is not null).ThenByDescending(f => f.AtUtc).Select(f =>
        {
            // Was eine frühere Version noch nicht kannte, lässt sich inzwischen vielleicht benennen.
            var known = f.Cause == InstallCauses.Unknown ? InstallCauses.Find(f.Source, f.Code, f.Inner, f.Message, f.Detail) : f.Cause;
            var cause = InstallCauses.For(known, f.Code, f.Message, f.Log);
            return new Row(f.Id, f.AgentId, f.Hostname, f.Customer, f.CustomerId, f.Site, tracker.IsConnected(f.AgentId), f.AtUtc, f.Action == InstallActions.CleanReinstall ? InstallActions.Reinstall : f.Action, f.Key, f.Title, f.Source, SourceName(f.Source), f.Version,
                f.Code is { } c ? InstallCauses.Show(c) : null, f.Inner is { } i ? InstallCauses.Show(i) : null, cause.Key, cause.Text, cause.Advice, f.Detail, f.Message, f.AsUser, f.Log, f.FixedUtc,
                f.FixedUtc is null && !f.Custom && Again(f.Action, f.Key) is { } step && access.Has(step.Permission, f.CustomerId),
                f.FixedUtc is null && installs.For(f.AgentId, f.Action, f.Key) is { } job ? Updates.InstallQueues.Text(job) : null,
                f.Custom ? null : PackageOf(f.Action, f.Key, f.Source));
        }).ToList();
    }

    private string SourceName(string source) => source switch
    {
        "windows" => "Windows Update", "msi" => "Windows Installer", "inno" => "Inno Setup", "nsis" => "NSIS", "exe" => "Eigenes Programm", "winget" => "Winget", "dpkg" => "apt", OwnPackaging.Manager => "Eigenes Paket",
        _ when extensions.IsSource(source) => extensions.Label(source),
        _ => SoftwareUpdateList.SourceLabel(source),
    };

    // ---------- Ein Fall ----------

    /// <summary>Ein Fall samt Protokoll: nach Nummer, nach Auftrag des Agents oder der letzte offene zu einem Paket.</summary>
    public async Task<IActionResult> OnGetEntryAsync(Guid? id, Guid? agent, string? job, string? key, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.SoftwareViewErrors)) return Forbid();
        if (await FindAsync(access, id, agent, job, key, ct) is not { } entry) return NotFound();
        var row = (await RowsAsync(access, db.InstallFailures.AsNoTracking().Where(f => f.Id == entry.Id), ct)).Single();
        return new JsonResult(new { entry = row, output = InstallLog.Unpack(entry.Log) });
    }

    private Task<InstallFailureEntity?> FindAsync(EffectiveAccess access, Guid? id, Guid? agent, string? job, string? key, CancellationToken ct)
    {
        var list = Visible(access, agent);
        if (id is not null) return list.FirstOrDefaultAsync(f => f.Id == id, ct);
        if (agent is null) return Task.FromResult<InstallFailureEntity?>(null);
        if (!string.IsNullOrEmpty(job)) return list.FirstOrDefaultAsync(f => f.JobId == job, ct);
        if (string.IsNullOrEmpty(key)) return Task.FromResult<InstallFailureEntity?>(null);
        var lower = key.ToLowerInvariant();
        return list.Where(f => f.Key.ToLower() == lower && f.Action != InstallActions.Uninstall).OrderByDescending(f => f.AtUtc).FirstOrDefaultAsync(ct);
    }

    public async Task<IActionResult> OnGetLogAsync(Guid id, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.SoftwareViewErrors)) return Forbid();
        if (await FindAsync(access, id, null, null, null, ct) is not { } entry || InstallLog.Unpack(entry.Log) is not { } text) return NotFound();
        var name = await db.Agents.AsNoTracking().Where(a => a.Id == entry.AgentId).Select(a => a.Hostname).FirstOrDefaultAsync(ct);
        return File(Encoding.UTF8.GetBytes(text.Replace("\n", "\r\n", StringComparison.Ordinal)), "text/plain; charset=utf-8", $"{Unfit().Replace($"{name}-{entry.Title}", "-").Trim('-', '.')}-{entry.AtUtc:yyyyMMdd-HHmm}.log");
    }

    [GeneratedRegex(@"[^A-Za-z0-9._-]+")] private static partial Regex Unfit();

    // ---------- Erneut versuchen ----------

    internal sealed record Step(string Permission, string Kind, Dictionary<string, string> Args, string Audit);

    [GeneratedRegex(@"^(?:HKLM64|HKLM32|HKU:[S0-9-]+|dpkg|rpm|flatpak|snap)\|.+$")] private static partial Regex Listed();
    [GeneratedRegex("^(?:[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}|[A-Za-z0-9][A-Za-z0-9.+_-]{0,127})$", RegexOptions.IgnoreCase)] private static partial Regex System();

    /// <summary>Derselbe Schritt noch einmal, oder null, wenn er vorher eine Entscheidung am Gerät braucht (BIOS, Übernahme, mehrere Pakete zusammen).</summary>
    internal Step? Again(string action, string key, string? version = null, bool asUser = false, string title = "")
    {
        if (action == InstallActions.Uninstall && Listed().IsMatch(key)) return new(Permissions.SoftwareUninstall, AgentActions.SoftwareUninstall, new() { ["id"] = key }, "software.uninstall");
        // Eigene Pakete laufen über die Aufträge im Patchmanagement, dort entstehen auch Dateien und Unterschrift.
        if (own.Book.Find(key) is not null) return action == InstallActions.Uninstall ? new(Permissions.SoftwareUninstall, AgentActions.OwnPackage, [], "package.own.uninstall") : new(Permissions.SoftwareInstallRepair, AgentActions.OwnPackage, [], "package.own.install");
        var source = key.Split(':', 2) is [var s, _] ? s : null;
        if (source is not null && (source is "winget" or "office" || UnixSources.Contains(source) || extensions.IsSource(source)))
        {
            var op = action switch { InstallActions.Install => "appinstall", InstallActions.Uninstall => "appuninstall", InstallActions.Reinstall or InstallActions.CleanReinstall => Reinstall.Op, _ => "appupgrade" };
            var args = new Dictionary<string, string> { ["op"] = op, ["id"] = key, ["name"] = title };
            if (op == "appinstall" && !string.IsNullOrEmpty(version)) args["version"] = version;
            if (op == Reinstall.Op) args["mode"] = action == InstallActions.CleanReinstall ? Reinstall.Clean : Reinstall.Over;
            if (asUser) args["runAs"] = "user";
            return new(op == "appuninstall" ? Permissions.SoftwareUninstall : Permissions.SoftwareInstallRepair, AgentActions.UpdateAction, args, "apps." + op);
        }
        return action == InstallActions.Upgrade && source is null && System().IsMatch(key) ? new(Permissions.UpdatesInstallNow, AgentActions.UpdateAction, new() { ["op"] = "install", ["ids"] = key }, "updates.install") : null;
    }
    private static readonly string[] UnixSources = ["apt", "dnf", "zypper", "pacman", "brew", "cask", "snap", "flatpak", "mau", "apk", "opkg", "pkg", "opnsense", "truenas", "plugin", "homeassistant"];

    /// <summary>Kennung für „Neu installieren“, wenn der Fehler zu einem einzelnen Paket gehört, sonst null.</summary>
    internal string? PackageOf(string action, string key, string source)
    {
        if (action == InstallActions.Uninstall) return null;
        // Systempakete stehen ohne Quelle in der Liste, der Rest als „quelle:paket“.
        var package = key.Contains(':') ? key : source is "apt" or "dnf" or "zypper" or "pacman" ? $"{source}:{key}" : null;
        return package is not null && IsPackage(package) && Reinstall.Modes(package.Split(':')[0]).Count > 0 ? package : null;
    }

    [GeneratedRegex(@"^([a-z][a-z0-9]{1,15}):[A-Za-z0-9][A-Za-z0-9._+\-@/]{0,127}$")] private static partial Regex Package();
    private bool IsPackage(string text) => Package().Match(text) is { Success: true } m && (m.Groups[1].Value is "winget" || UnixSources.Contains(m.Groups[1].Value) || extensions.IsSource(m.Groups[1].Value));

    // ---------- Neu installieren ----------

    public sealed record Wanted(Guid Agent, string? Package, string? Name);

    /// <summary>
    /// Installiert vorhandene Programme neu (ab 0.80.0), von allen Seiten aus. mode = over (darüber) oder clean (erst deinstallieren). Geräte, die offline sind, holen es nach.
    /// </summary>
    public async Task<IActionResult> OnPostReinstallAsync(string? items, string? mode, string? from, CancellationToken ct)
    {
        List<Wanted>? list;
        try { list = global::System.Text.Json.JsonSerializer.Deserialize<List<Wanted>>(items ?? "", global::System.Text.Json.JsonSerializerOptions.Web); }
        catch (global::System.Text.Json.JsonException) { return BadRequest(); }
        if (list is not { Count: > 0 and <= SoftwareUpdatesModel.MaxDevicesPerRun } || mode is not (Reinstall.Over or Reinstall.Clean) || list.Any(w => w?.Package is not { } p || !IsPackage(p) || !Reinstall.Allows(p, mode))) return BadRequest();
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.SoftwareInstallRepair)) return Forbid();
        var ids = list.Select(w => w.Agent).Distinct().ToList();
        var agents = await UserAccess.FilterDevices(db.Agents.AsNoTracking().Include(a => a.Site), access, Permissions.SoftwareInstallRepair).Where(a => ids.Contains(a.Id) && a.RemovalRequestedUtc == null).ToDictionaryAsync(a => a.Id, ct);
        var where = from switch { "updates" => "„Ausstehende Software-Updates“", "errors" => "„Installationsfehler“", "vulnerabilities" => "„Schwachstellen“", _ => "das Gerät" };
        var results = new List<object>();
        var denied = 0;
        foreach (var w in list.DistinctBy(w => (w.Agent, w.Package!.ToLowerInvariant())))
        {
            // Wer erst deinstalliert, braucht auch dafür das Recht.
            if (!agents.TryGetValue(w.Agent, out var agent) || mode == Reinstall.Clean && !access.Has(Permissions.SoftwareUninstall, agent.Site?.CustomerId)) { denied++; continue; }
            var name = (w.Name ?? "").Trim();
            if (name.Length is 0 or > 120 || name.Any(char.IsControl)) name = w.Package!.Split(':', 2)[1];
            AgentActionResult r;
            if (!AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.ReinstallMinVersion))
                r = new(false, $"„Neu installieren“ braucht am Gerät mindestens Agent {AgentFeatures.ReinstallMinVersion}, installiert ist {agent.AgentVersion}.");
            else
            {
                var args = new Dictionary<string, string> { ["op"] = Reinstall.Op, ["id"] = w.Package!, ["name"] = name, ["mode"] = mode };
                try { r = await deviceActions.RunAsync(agent, Permissions.SoftwareInstallRepair, AgentActions.UpdateAction, args, "apps." + Reinstall.Op, $"{name} ({w.Package}), {(mode == Reinstall.Clean ? "erst deinstalliert" : "darüber installiert")}, über {where}", ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { r = new(false, "Agent hat nicht geantwortet."); }
            }
            results.Add(new { agent = w.Agent, device = agent.Hostname, package = w.Package, name, r.Ok, message = Texts.Say(r.Message), queued = r.Queued(), job = r.JobId() });
        }
        return new JsonResult(new { results, denied });
    }

    public async Task<IActionResult> OnPostRetryAsync(string? ids, CancellationToken ct)
    {
        var wanted = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().ToList();
        if (wanted.Count is 0 or > SoftwareUpdatesModel.MaxDevicesPerRun) return BadRequest();
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.SoftwareViewErrors)) return Forbid();
        var failures = await Visible(access, null).Where(f => wanted.Contains(f.Id) && !f.Custom).ToListAsync(ct);
        var devices = failures.Select(f => f.AgentId).Distinct().ToList();
        var agents = await db.Agents.AsNoTracking().Include(a => a.Site).Where(a => devices.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var results = new List<object>();
        foreach (var f in failures.DistinctBy(f => (f.AgentId, f.Action, f.Key.ToLowerInvariant())))
        {
            var agent = agents[f.AgentId];
            if (Again(f.Action, f.Key, f.Version, f.AsUser, f.Title) is not { } step || !access.Has(step.Permission, agent.Site?.CustomerId)) continue;
            AgentActionResult r;
            if (step.Kind == AgentActions.OwnPackage)
            {
                var (ok, message) = await OwnAgainAsync(f, agent, ct);
                results.Add(new { f.Id, agent = f.AgentId, device = agent.Hostname, Ok = ok, message = Texts.Say(message), queued = ok });
                continue;
            }
            try { r = await deviceActions.RunAsync(agent, step.Permission, step.Kind, step.Args, step.Audit, $"{f.Title} ({f.Key}), über „Installationsfehler“", ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { r = new(false, "Agent hat nicht geantwortet."); }
            results.Add(new { f.Id, agent = f.AgentId, device = agent.Hostname, r.Ok, message = Texts.Say(r.Message), queued = r.Queued() });
        }
        if (results.Count > 0) _ = Task.Run(() => packages.RunAsync(CancellationToken.None), CancellationToken.None);
        return new JsonResult(new { results, denied = wanted.Count - results.Count });
    }

    private async Task<(bool Ok, string Message)> OwnAgainAsync(InstallFailureEntity f, AgentEntity agent, CancellationToken ct)
    {
        var item = own.Book.Find(f.Key)!;
        var uninstall = f.Action == InstallActions.Uninstall;
        if (!uninstall && packages.Book.ExceptionsFor(agent.Id, agent.Site?.CustomerId).Any(e => e.PackageId.Equals(item.Key, StringComparison.OrdinalIgnoreCase))) return (false, Packages.PackageGuard.Refusal);
        // Eine feste ältere Version bleibt es. Gibt es inzwischen eine neuere als die gescheiterte, ist die dran.
        // Ein Testlauf bleibt ein Testlauf, dafür braucht die Version keine Freigabe.
        var last = uninstall ? null : await db.PackageJobs.AsNoTracking().Where(j => j.AgentId == agent.Id && j.PackageId == f.Key && j.Action != Packages.PackageRules.Uninstall && j.State != PackageJobEntity.Skipped).OrderByDescending(j => j.CreatedUtc).FirstOrDefaultAsync(ct);
        var test = last?.Occasion == Packages.PackageRules.Test && item.Find(last.Version) is { Released: false };
        var version = test ? last!.Version : !uninstall && item.Find(f.Version) is { Released: true } old && old != item.Newest && f.Action == InstallActions.Install ? old.Version : null;
        var by = User.FindFirst("bastion:display")?.Value ?? User.Identity?.Name ?? "";
        var (_, already) = await packages.QueueAsync(db, [agent.Id], new(item.Key, item.Name, version), f.Action, OwnPackaging.Manager, f.AsUser ? Packages.PackageRules.User : Packages.PackageRules.System, by, ct, test ? Packages.PackageRules.Test : Packages.PackageRules.Manual);
        if (already > 0) return (false, "Dasselbe Paket steht auf diesem Gerät schon an.");
        await audit.WriteAsync(uninstall ? "package.own.uninstall" : "package.own.install", item.Name, $"{item.Key} auf {agent.Hostname}, noch einmal über „Installationsfehler“", ct);
        return (true, tracker.IsConnected(agent.Id) ? "Der nächste Versuch läuft." : "Das Gerät ist offline. Es geht los, sobald es wieder da ist.");
    }
}
