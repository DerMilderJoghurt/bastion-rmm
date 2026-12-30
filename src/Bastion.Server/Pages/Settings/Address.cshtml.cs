using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Haupt- und zweite Adresse von Bastion (ab 0.113.0), dazu der Wechsel: welche Geräte schon umgezogen sind und welche noch fehlen.</summary>
[RequirePermission(Permissions.SettingsAddressView, global: true, Change = Permissions.SettingsAddress)]
public sealed class AddressModel(BastionDbContext db, ServerAddresses addresses, Updates.ExtensionCatalog extensions, AuditLog audit, Demo.DemoMode demo) : PageModel
{
    public const int MostRows = 1000;

    /// <param name="Via">Adresse, über die das Gerät zuletzt da war; null = seit dem Update auf 0.113.0 nicht verbunden.</param>
    public sealed record Missing(Guid Id, string Name, string Customer, string Site, string? Via, string Agent, bool Old, DateTimeOffset? Seen);

    public ServerAddresses Addresses => addresses;
    public bool Demo => demo.Enabled;
    public string Here => $"{Request.Scheme}://{Request.Host}";
    public int Devices { get; private set; }
    public int OnMain { get; private set; }
    public int OnSecond { get; private set; }
    public IReadOnlyList<Missing> Rows { get; private set; } = [];
    [TempData] public string? Message { get; set; }
    [TempData] public string? Failed { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        if (addresses.Main.Length == 0) return;
        var (main, second) = (ServerAddresses.HostOf(addresses.Main), ServerAddresses.HostOf(addresses.Second));
        var hosts = await db.Agents.AsNoTracking().GroupBy(a => a.ServerHost).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        (Devices, OnMain) = (hosts.Sum(h => h.Count), hosts.Where(h => h.Key == main).Sum(h => h.Count));
        OnSecond = second.Length == 0 ? 0 : hosts.Where(h => h.Key == second).Sum(h => h.Count);
        if (!addresses.Saved || OnMain == Devices) return;
        var rows = await db.Agents.AsNoTracking().Where(a => a.ServerHost == null || a.ServerHost != main).OrderBy(a => a.Hostname).Take(MostRows)
            .Select(a => new { a.Id, a.Hostname, Customer = a.Site!.Customer!.Name, Site = a.Site!.Name, a.ServerHost, a.AgentVersion, a.LastSeenUtc }).ToListAsync(ct);
        Rows = [.. rows.Select(a => new Missing(a.Id, a.Hostname, a.Customer ?? "", a.Site ?? "", a.ServerHost, a.AgentVersion ?? "", !AgentFeatures.Supports(a.AgentVersion, AgentFeatures.AddressesMinVersion), a.LastSeenUtc))];
    }

    /// <param name="Anyway">Auch dann speichern, wenn Bastion die Adresse selbst nicht erreicht oder Geräte noch eine benutzen, die wegfällt.</param>
    public sealed record Input(string? Main, string? Second, bool Anyway);

    public async Task<IActionResult> OnPostAsync(Input input, CancellationToken ct)
    {
        var ((main, wrong), (second, wrongSecond)) = (ServerAddresses.Clean(input.Main), ServerAddresses.Clean(input.Second));
        if (wrong is not null) return No($"Hauptadresse: {wrong}");
        if (wrongSecond is not null) return No($"Zweite Adresse: {wrongSecond}");
        main ??= addresses.Variable;
        second ??= "";
        if (main.Length == 0) return No("Trage eine Hauptadresse ein.");
        // Wer nur die Hauptadresse ändert, will umziehen. Ohne die alte Adresse fänden Geräte, die gerade aus sind, nicht mehr hierher.
        if (second.Length == 0 && addresses.Second.Length == 0 && addresses.Main.Length > 0 && !ServerAddresses.Same(main, addresses.Main)) second = addresses.Main;
        return await ChangeAsync(main, ServerAddresses.Same(main, second) ? "" : second, input.Anyway, ct);
    }

    /// <summary>Die zweite Adresse wird zur Hauptadresse und umgekehrt.</summary>
    public Task<IActionResult> OnPostSwapAsync(bool anyway, CancellationToken ct)
        => addresses.Second.Length == 0 ? Task.FromResult(No("Trage zuerst eine zweite Adresse ein.")) : ChangeAsync(addresses.Second, addresses.Main, anyway, ct);

    private async Task<IActionResult> ChangeAsync(string main, string second, bool anyway, CancellationToken ct)
    {
        if (demo.Enabled) return No("In der Demo lässt sich das nicht ändern.");
        var (oldMain, oldSecond, first) = (addresses.Main, addresses.Second, !addresses.Saved);
        if (!first && main == oldMain && second == oldSecond) { Message = "Gespeichert."; return RedirectToPage(); }
        foreach (var url in new[] { main, second }.Where(u => u.Length > 0 && !(addresses.Saved && ServerAddresses.Same(u, oldMain))))
        {
            var (reach, text) = await addresses.CheckAsync(url, ct);
            if (reach == ServerAddresses.Reach.Other) return No($"{url}: {text} So würden deine Geräte Bastion nicht mehr finden.");
            if (reach == ServerAddresses.Reach.None && !anyway) return No($"{url}: {text} Stimmt die Adresse trotzdem, schalte „Trotzdem speichern“ ein.");
        }
        var gone = new[] { oldMain, oldSecond }.Where(u => u.Length > 0 && !ServerAddresses.Same(u, main) && !ServerAddresses.Same(u, second)).Select(ServerAddresses.HostOf).ToList();
        if (!first && !anyway && gone.Count > 0 && await db.Agents.CountAsync(a => a.ServerHost != null && gone.Contains(a.ServerHost), ct) is > 0 and var left)
            return No($"Geräte, die zuletzt über eine Adresse da waren, die jetzt wegfällt: {left}. Warte, bis sie umgezogen sind, oder schalte „Trotzdem speichern“ ein. Diese Geräte finden Bastion danach nur, solange die alte Adresse noch antwortet.");
        await addresses.SaveAsync(db, main, second, ct);
        audit.Compare("Hauptadresse", oldMain, main).Compare("Zweite Adresse", oldSecond, second);
        await audit.WriteAsync("settings.address", null, second.Length > 0 ? $"{main} · {second}" : main, ct);
        await extensions.PushAsync();
        Message = "Gespeichert.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostCheckAsync(CancellationToken ct)
    {
        if (addresses.All.Count == 0) return No("Trage zuerst eine Hauptadresse ein.");
        foreach (var url in addresses.All)
            if (await addresses.CheckAsync(url, ct) is (not ServerAddresses.Reach.Same, var text)) return No($"{url}: {text}");
        Message = addresses.All.Count == 1 ? "Unter dieser Adresse antwortet dieses Bastion." : "Unter beiden Adressen antwortet dieses Bastion.";
        return RedirectToPage();
    }

    private IActionResult No(string why) { Failed = why; return RedirectToPage(); }
}
