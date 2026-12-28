using System.Net;
using Bastion.Server.Data;
using Bastion.Server.Geo;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Settings;

/// <summary>Von wo aus man Bastion öffnen darf, Sperrliste, Reverse Proxy und Länder-Datenbank (ab 0.89.0).</summary>
[RequirePermission(Permissions.SettingsAccessView, global: true, Change = Permissions.SettingsAccess)]
[HandlerPermission(Permissions.SettingsAccessBlock, "Block", "Unblock")]
public sealed class AccessModel(BastionDbContext db, AccessGuard guard, ProxySettings proxies, GeoData geo, LoginSessions sessions, UserAccess access, AuditLog audit, Demo.DemoMode demo) : PageModel
{
    /// <summary>Schnellwahl über der Länderliste.</summary>
    public static readonly (string Label, string[] Codes)[] Groups =
    [
        ("DACH", ["DE", "AT", "CH"]),
        ("EU", ["AT", "BE", "BG", "CY", "CZ", "DE", "DK", "EE", "ES", "FI", "FR", "GR", "HR", "HU", "IE", "IT", "LT", "LU", "LV", "MT", "NL", "PL", "PT", "RO", "SE", "SI", "SK"]),
        ("EWR und Schweiz", ["AT", "BE", "BG", "CH", "CY", "CZ", "DE", "DK", "EE", "ES", "FI", "FR", "GR", "HR", "HU", "IE", "IS", "IT", "LI", "LT", "LU", "LV", "MT", "NL", "NO", "PL", "PT", "RO", "SE", "SI", "SK"]),
    ];
    private static readonly string[] LocalNets = ["10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7"];
    public static readonly int[] BlockChoices = [60, 1440, 10080, 43200];

    /// <summary>Was in den Feldern steht: gespeichert oder, nach einem Fehler, eben eingegeben.</summary>
    public AccessRules Rules { get; private set; } = new();
    public string ProxyText { get; private set; } = "";
    public ProxySettings Proxies => proxies;
    public GeoData Geo => geo;
    public AccessGuard Guard => guard;
    public bool Demo => demo.Enabled;
    public string LocalText => string.Join('\n', LocalNets);

    public string Ip { get; private set; } = "";
    public string Place { get; private set; } = "";
    public string Peer { get; private set; } = "";
    /// <summary>Ein Proxy steht davor, dem Bastion nicht glaubt.</summary>
    public bool Hidden { get; private set; }
    public string Forwarded { get; private set; } = "";
    public AccessDenial? Denial { get; private set; }

    public sealed record HostRow(string Host, string Addresses, string? Error);
    public IReadOnlyList<HostRow> Hosts { get; private set; } = [];
    public IReadOnlyList<(IpBlock Block, string Place)> Blocks { get; private set; } = [];

    public string? BlockAddress { get; private set; }
    public string? BlockNote { get; private set; }
    [TempData] public string? Message { get; set; }
    public string? Error { get; private set; }

    private IPAddress? Own => HttpContext.Connection.RemoteIpAddress;

    public void OnGet(string? block) => (_, BlockAddress) = (Show(guard.Rules), AccessEntry.Parse(block)?.Text);

    private PageResult Show(AccessRules rules, string? error = null, string? proxyText = null)
    {
        (Rules, Error, ProxyText) = (rules, error, proxyText ?? proxies.Own);
        if (Own is { } own)
        {
            Ip = AccessEntry.Plain(own).ToString();
            Place = guard.PlaceOf(Ip).Text;
            Denial = guard.Check(own);
        }
        Peer = ProxySettings.PeerOf(HttpContext) is { } peer ? AccessEntry.Plain(peer).ToString() : "";
        (Hidden, Forwarded) = (ProxySettings.IsUntrusted(HttpContext), ProxySettings.ForwardedOf(HttpContext));
        Hosts = [.. AccessRules.Lines(guard.Rules.AllowList).Select(AccessEntry.Parse).Select(e => e?.Host).OfType<string>().Distinct()
            .Select(h => guard.HostOf(h) is { } s ? new HostRow(h, string.Join(", ", s.Addresses), s.Error) : new HostRow(h, "", null))];
        Blocks = [.. guard.Blocks.OrderByDescending(b => b.CreatedUtc).Select(b => (b, guard.PlaceOf(b.Entry.Net is { } net ? net.BaseAddress.ToString() : null).Text))];
        return Page();
    }

    private async Task<IActionResult> SaveAsync(AccessRules wanted, string done, CancellationToken ct)
    {
        var old = guard.Rules.Summary;
        if (await guard.SaveAsync(db, wanted, Own, ct) is { } error) return Show(wanted, error);
        if (guard.Rules.Summary is var now && now != old) await audit.WriteAsync("settings.access", null, $"{old} → {now}", ct);
        Message = done + await EndAsync();
        return RedirectToPage();
    }

    /// <summary>Wer jetzt draußen ist, soll nicht mit seiner alten Anmeldung weiterarbeiten.</summary>
    private async Task<string> EndAsync()
        => await guard.EndSessionsAsync(sessions, UserService.SessionId(User), audit) switch { 0 => "", 1 => " 1 Anmeldung wurde beendet.", var n => $" {n} Anmeldungen wurden beendet." };

    public Task<IActionResult> OnPostAsync(string? countryMode, string[]? countries, string? allowList, bool onlyAllowed, CancellationToken ct)
        => SaveAsync(guard.Rules with { CountryMode = countryMode ?? AccessRules.Off, Countries = countries ?? [], AllowList = allowList ?? "", OnlyAllowed = onlyAllowed }, "Gespeichert. Gilt sofort.", ct);

    public Task<IActionResult> OnPostAutoAsync(int attempts, int window, int minutes, bool local, CancellationToken ct)
        => SaveAsync(guard.Rules with { Attempts = attempts, Window = window, Minutes = minutes, SkipLocal = !local }, "Gespeichert. Gilt ab dem nächsten Fehlversuch.", ct);

    public async Task<IActionResult> OnPostBlockAsync(string? address, string? note, int minutes, CancellationToken ct)
    {
        var (block, error) = await guard.BlockAsync(db, address, note ?? "", minutes, access.UserName, auto: false, Own, ct);
        if (block is null)
        {
            Show(guard.Rules, error);
            (BlockAddress, BlockNote) = (address, note);
            return Page();
        }
        await audit.WriteAsync("access.block", block.Entry.Text, $"{(minutes == 0 ? "dauerhaft" : "für " + AccessRules.Span(minutes))}{(block.Note.Length > 0 ? ", " + block.Note : "")}", ct);
        Message = $"{block.Entry.Text} ist gesperrt." + await EndAsync();
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostUnblockAsync(Guid id, CancellationToken ct)
    {
        if (await guard.UnblockAsync(db, id, ct) is { } gone)
        {
            await audit.WriteAsync("access.unblock", gone, "", ct);
            Message = $"{gone} ist nicht mehr gesperrt.";
        }
        else Message = "Dieser Eintrag ist nicht mehr da.";
        return RedirectToPage();
    }

    /// <summary>Wem Bastion die Adresse des Besuchers glaubt.</summary>
    public async Task<IActionResult> OnPostProxyAsync(string? proxyList, bool add, CancellationToken ct)
    {
        if (add && ProxySettings.PeerOf(HttpContext) is { } peer) proxyList = $"{proxies.Own}\n{AccessEntry.Plain(peer)}";
        var (text, error) = ProxySettings.Check(proxyList);
        if (text is null) return Show(guard.Rules, error, proxyList);
        // Danach gilt eine andere Adresse. Die darf nicht gerade gesperrt sein, sonst sperrt man sich damit selbst aus.
        if (proxies.AddressWith(HttpContext, text) is { } next && guard.Check(next) is { } denial)
            return Show(guard.Rules, $"{AccessGuard.SelfLock} (deine Adresse wäre dann {AccessEntry.Plain(next)}, {denial.Reason}).", proxyList);
        if (text != proxies.Own)
        {
            var old = proxies.Own;
            await proxies.SaveAsync(db, text, ct);
            static string One(string list) => list.Length == 0 ? "keine" : list.Replace("\n", ", ");
            await audit.WriteAsync("settings.proxies", null, $"{One(old)} → {One(text)}", ct);
        }
        Message = "Gespeichert. Gilt sofort.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostGeoAsync(bool auto, string? mode, int hours, string? at, int[]? days, CancellationToken ct)
    {
        var fixedTime = mode == "fixed";
        var timing = geo.Timing with { Auto = auto };
        // Ausgeschaltet schickt der Browser die ausgeblendeten Felder zwar mit, sie sollen aber nichts verhindern.
        if (auto) timing = new(true, fixedTime ? geo.Timing.Hours : hours, fixedTime ? at ?? "" : "", fixedTime ? (days ?? []).Where(d => d is >= 0 and <= 6).Aggregate(0, (sum, d) => sum | 1 << d) : GeoTiming.EveryDay);
        if (!timing.Valid || auto && fixedTime && timing.At.Length == 0) return Show(guard.Rules, "Bitte eine Uhrzeit und mindestens einen Wochentag wählen.");
        if (timing != geo.Timing)
        {
            var old = geo.Timing.Text;
            await geo.SaveTimingAsync(db, timing, ct);
            await audit.WriteAsync("settings.geotiming", null, $"{old} → {timing.Text}", ct);
        }
        Message = "Gespeichert.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRefreshAsync(CancellationToken ct)
    {
        geo.Refresh();
        await audit.WriteAsync("settings.mapdata", "Länder-Datenbank", "", ct);
        Message = "Bastion sieht nach neuen Daten. Das kann ein paar Minuten dauern.";
        return RedirectToPage();
    }
}
