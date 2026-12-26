using System.Net;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using IPNetwork = System.Net.IPNetwork;

namespace Bastion.Server;

public static class ReverseProxy
{
    /// <summary>
    /// Liest Bastion:TrustedProxies, z. B. "192.168.1.1" oder "192.168.1.0/24, fd00::/8".
    /// "*" vertraut jeder Adresse (nur verwenden, wenn der Server-Port von außen nicht erreichbar ist).
    /// </summary>
    public static IReadOnlyList<IPNetwork> ParseTrustedProxies(string? value)
    {
        var result = new List<IPNetwork>();
        foreach (var entry in (value ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (entry == "*")
            {
                result.Add(IPNetwork.Parse("0.0.0.0/0"));
                result.Add(IPNetwork.Parse("::/0"));
                continue;
            }

            if (IPNetwork.TryParse(entry, out var network))
                result.Add(network);
            else if (IPAddress.TryParse(entry, out var ip))
                result.Add(new IPNetwork(ip, ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128));
            else
                throw new InvalidOperationException($"Bastion:TrustedProxies: '{entry}' ist keine gültige IP-Adresse oder kein Netz.");

            // Docker liefert IPv4-Clients teils als IPv4-gemappte IPv6-Adresse (::ffff:a.b.c.d).
            var last = result[^1];
            if (last.BaseAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                result.Add(new IPNetwork(last.BaseAddress.MapToIPv6(), 96 + last.PrefixLength));
        }
        return result;
    }
}

/// <summary>
/// Welchen Reverse Proxys Bastion glaubt (ab 0.89.0 auch in den Einstellungen, Zugriff). Nur von ihnen gelten X-Forwarded-For, -Proto und -Host, sonst könnte sich jeder eine
/// beliebige Adresse geben. Was in <c>Bastion:TrustedProxies</c> steht, gilt immer.
/// </summary>
public sealed class ProxySettings(IConfiguration configuration, ILoggerFactory loggers)
{
    private const string Key = "signin.proxies";
    public const int MaxLines = 50;
    private static readonly object PeerItem = new(), HeaderItem = new();

    private volatile IReadOnlyList<IPNetwork> _all = [];
    private volatile RequestDelegate? _run;
    private RequestDelegate? _next;

    /// <summary>Aus der Umgebungsvariable, in der Oberfläche nicht änderbar.</summary>
    public string Fixed { get; } = configuration["Bastion:TrustedProxies"]?.Trim() ?? "";
    /// <summary>In den Einstellungen eingetragen, eine Zeile je Adresse oder Netz.</summary>
    public string Own { get; private set; } = "";
    public bool Any => _all.Count > 0;

    /// <summary>Wer die Anfrage wirklich gestellt hat, bevor ein X-Forwarded-For galt.</summary>
    public static IPAddress? PeerOf(HttpContext http) => http.Items[PeerItem] as IPAddress ?? http.Connection.RemoteIpAddress;
    /// <summary>X-Forwarded-For, wie es ankam.</summary>
    public static string ForwardedOf(HttpContext http) => http.Items[HeaderItem] as string ?? "";
    /// <summary>Hier steht ein Proxy davor, dem Bastion nicht glaubt: Alle Besucher haben dann seine Adresse.</summary>
    public static bool IsUntrusted(HttpContext http) => ForwardedOf(http).Length > 0 && Equals(PeerOf(http), http.Connection.RemoteIpAddress);

    /// <returns>Einheitliche Liste oder der Grund, warum sie nicht geht.</returns>
    public static (string? Text, string? Error) Check(string? list)
    {
        List<string> good = [];
        foreach (var line in AccessRules.Lines(list))
        {
            if (AccessEntry.Parse(line)?.Net is not { } net) return (null, $"„{line}“ ist weder IP-Adresse noch Netz.");
            if (net.PrefixLength < 8) return (null, $"„{line}“ ist zu groß. Trag nur die Adresse deines Reverse Proxys ein.");
            good.Add(AccessEntry.Parse(line)!.Text);
        }
        return good.Count > MaxLines ? (null, $"Es gehen höchstens {MaxLines} Einträge.") : (string.Join('\n', good.Distinct()), null);
    }

    private IReadOnlyList<IPNetwork> Networks(string own) => ReverseProxy.ParseTrustedProxies($"{Fixed} {own.Replace('\n', ' ')}");

    /// <summary>Adresse, die diese Anfrage mit einer anderen Liste hätte.</summary>
    public IPAddress? AddressWith(HttpContext http, string own)
    {
        var peer = PeerOf(http);
        if (peer is null || !Networks(own).Any(n => n.Contains(peer))) return peer;
        // Wie die Middleware: Es zählt der letzte Eintrag, den hat der Proxy selbst angehängt.
        return ForwardedOf(http).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) is [.., var last] && IPEndPoint.TryParse(last, out var end) ? end.Address : peer;
    }

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
        => Apply(await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct) is { } saved && Check(saved).Text is { } text ? text : "");

    public async Task SaveAsync(BastionDbContext db, string own, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = own;
        await db.SaveChangesAsync(ct);
        Apply(own);
    }

    internal void Apply(string own)
    {
        (Own, _all) = (own, Networks(own));
        if (_next is null) return;
        if (_all.Count == 0) { _run = _next; return; }
        // Eine neue Middleware statt neuer Einträge in der alten: Deren Listen lesen gerade andere Anfragen.
        var options = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost };
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        foreach (var network in _all) options.KnownIPNetworks.Add(network);
        _run = new ForwardedHeadersMiddleware(_next, loggers, Options.Create(options)).Invoke;
    }

    /// <summary>Muss ganz vorne stehen: Alles danach soll die echte Adresse sehen.</summary>
    public static void Use(IApplicationBuilder app)
    {
        var settings = app.ApplicationServices.GetRequiredService<ProxySettings>();
        app.Use(next =>
        {
            settings._next = next;
            settings.Apply(settings.Own);
            return http =>
            {
                http.Items[PeerItem] = http.Connection.RemoteIpAddress;
                if (http.Request.Headers["X-Forwarded-For"].ToString() is { Length: > 0 } header) http.Items[HeaderItem] = header.Length > 200 ? header[^200..] : header;
                return settings._run!(http);
            };
        });
    }
}
