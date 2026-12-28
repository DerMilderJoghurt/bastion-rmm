using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Discovery;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Einstellungen, Netzwerk (ab 0.70.2): Gerätekategorien und die Ports für den Netzwerkscan.</summary>
[RequirePermission(Permissions.SettingsNetworkView, global: true, Change = Permissions.SettingsNetwork)]
public sealed class NetworkModel(BastionDbContext db, DeviceCategories categories, AuditLog audit) : PageModel
{
    [TempData] public string? Message { get; set; }
    [BindProperty(SupportsGet = true)] public string? Tab { get; set; }
    public string? Error { get; private set; }
    public string Ports { get; private set; } = "";
    public object? Data { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        Ports = Text(await ScanPorts.LoadAsync(db, ct));
        Data = await StateAsync(ct);
    }

    /// <summary>Für „Standard“ neben dem Feld (ab 0.97.2).</summary>
    public string StandardPorts => Text(ScanPorts.Default);

    private static string Text(IEnumerable<int> ports) => string.Join(", ", ports);

    public async Task<IActionResult> OnPostPortsAsync(string? ports, bool standard, CancellationToken ct)
    {
        Tab = "ports";
        if ((standard ? ScanPorts.Default : ScanPorts.Parse(ports)) is not { } list)
        {
            (Ports, Error) = (ports ?? "", $"Bitte nur Portnummern von 1 bis 65535 angeben, mindestens eine und höchstens {ScanPorts.Max}.");
            Data = await StateAsync(ct);
            return Page();
        }
        await ScanPorts.SaveAsync(db, list, ct);
        await audit.WriteAsync("settings.general", null, $"Ports für den Netzwerkscan: {Text(list)}", ct);
        Message = "Ports gespeichert. Sie gelten ab dem nächsten Scan.";
        return RedirectToPage(new { tab = "ports" });
    }

    // ---- Kategorien ----
    private async Task<object> StateAsync(CancellationToken ct)
    {
        var agents = await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).Select(a => new { a.OsPlatform, a.DeviceType, a.DeviceTypeOverride, a.IsLaptop })
            .GroupBy(a => a).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var count = agents.Select(a => (NetworkDeviceKinds.ForAgent(a.Key.OsPlatform, a.Key.DeviceType, a.Key.DeviceTypeOverride, a.Key.IsLaptop).Key, a.Count))
            .Concat((await db.NetworkDevices.AsNoTracking().GroupBy(d => d.Kind).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct)).Select(g => (NetworkDeviceKinds.Find(g.Key).Key, g.Count)))
            .GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.Sum(x => x.Count));
        return new
        {
            kinds = NetworkDeviceKinds.All.Select(k => new { k.Key, k.Label, k.Symbol, k.Color, k.Active, k.Own, devices = count.GetValueOrDefault(k.Key) }),
            symbols = NetworkDeviceKinds.Symbols, colors = NetworkDeviceKinds.Colors.Select(c => new { key = c.Key, label = c.Label }),
        };
    }

    private async Task<IActionResult> ChangeAsync(Func<List<NetworkDeviceKinds.Kind>, string?> change, Func<string?> done, CancellationToken ct)
    {
        if (await categories.ChangeAsync(db, change, ct) is { } error) return new JsonResult(new { error });
        if (done() is { } text) await audit.WriteAsync("settings.categories", null, text, ct);
        return new JsonResult(await StateAsync(ct));
    }

    public Task<IActionResult> OnPostSaveAsync(string? key, string? label, string? symbol, string? color, bool active, CancellationToken ct)
    {
        string? text = null;
        return ChangeAsync(list =>
        {
            label = label?.Trim() ?? "";
            if (label.Length is 0 or > DeviceCategories.MaxName) return $"Bitte einen Namen mit höchstens {DeviceCategories.MaxName} Zeichen angeben.";
            if (list.Any(k => k.Key != key && string.Equals(k.Label, label, StringComparison.OrdinalIgnoreCase))) return $"„{label}“ gibt es schon.";
            var next = new NetworkDeviceKinds.Kind(string.IsNullOrEmpty(key) ? DeviceCategories.NewKey() : key, label, symbol ?? "", color ?? "", active);
            var at = list.FindIndex(k => k.Key == next.Key);
            if (at < 0 && !string.IsNullOrEmpty(key)) return "Die Kategorie gibt es nicht mehr.";
            if (at >= 0)
            {
                text = list[at] == next ? null : list[at].Label == label ? $"{label} geändert" : $"{list[at].Label} heißt jetzt {label}";
                list[at] = next;
                return null;
            }
            // Eigene kommen vor „Sonstiges“, das bleibt so lange am Ende, wie es dort steht.
            list.Insert(list[^1].Key == NetworkDeviceKinds.Other ? list.Count - 1 : list.Count, next);
            text = $"{label} angelegt";
            return null;
        }, () => text, ct);
    }

    public Task<IActionResult> OnPostToggleAsync(string key, bool active, CancellationToken ct)
    {
        string? text = null;
        return ChangeAsync(list =>
        {
            var at = list.FindIndex(k => k.Key == key);
            if (at < 0) return "Die Kategorie gibt es nicht mehr.";
            list[at] = list[at] with { Active = active };
            text = $"{list[at].Label} {(active ? "eingeschaltet" : "ausgeschaltet")}";
            return null;
        }, () => text, ct);
    }

    public Task<IActionResult> OnPostOrderAsync(string[] keys, CancellationToken ct) => ChangeAsync(list =>
    {
        // Was inzwischen dazukam, behält seinen Platz hinter den übrigen.
        var sorted = list.OrderBy(k => Array.IndexOf(keys, k.Key) is >= 0 and var i ? i : int.MaxValue).ToList();
        list.Clear();
        list.AddRange(sorted);
        return null;
    }, () => "Reihenfolge geändert", ct);

    /// <summary>Was an einer eigenen Kategorie hängt, bevor sie gelöscht wird.</summary>
    public async Task<IActionResult> OnGetUsageAsync(string key, CancellationToken ct) => new JsonResult(new
    {
        devices = await db.NetworkDevices.CountAsync(d => d.Kind == key, ct),
        rules = (await DeviceCategories.RulesAsync(db, key, ct)).Select(r => r.Name),
    });

    public async Task<IActionResult> OnPostDeleteAsync(string key, string? replace, CancellationToken ct)
    {
        var kind = NetworkDeviceKinds.All.FirstOrDefault(k => k.Key == key);
        if (kind is null) return new JsonResult(await StateAsync(ct));
        if (!kind.Own) return new JsonResult(new { error = "Mitgelieferte Kategorien lassen sich nur abschalten." });
        var target = NetworkDeviceKinds.All.FirstOrDefault(k => k.Key == replace && k.Key != key);
        var rules = await DeviceCategories.RulesAsync(db, key, ct);
        var devices = await db.NetworkDevices.Where(d => d.Kind == key).ToListAsync(ct);
        if (target is null && (devices.Count > 0 || rules.Count > 0)) return new JsonResult(new { error = "Bitte eine Kategorie wählen, die an ihre Stelle tritt." });
        foreach (var d in devices) d.Kind = target!.Key;
        foreach (var r in rules)
        {
            var branches = AssignmentBranches.Of(r);
            foreach (var branch in branches.Rules) DeviceCategories.Replace(branch.Filter, key, target!.Key);
            branches.Store(r);
        }
        return await ChangeAsync(list => { list.RemoveAll(k => k.Key == key); return null; }, () => $"{kind.Label} gelöscht{(target is null || devices.Count + rules.Count == 0 ? "" : $", ersetzt durch {target.Label}")}", ct);
    }
}
