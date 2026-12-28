using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Bastion.Agent.Actions;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Platform.Inventory;

/// <summary>
/// Wer unter Windows welches Zertifikat benutzt und ob es sich selbst erneuert (ab 0.104.0). Gelesen werden nur Fingerabdrücke, private Schlüssel fasst der Agent nicht an.
/// Unter Linux macht das der Go-Agent (certs.go).
/// </summary>
internal static partial class CertificateUses
{
    /// <summary>Eine Adresse, an der Windows (http.sys) ein Zertifikat zeigt, zum Beispiel „0.0.0.0:443“.</summary>
    internal sealed record Binding(string Address, string Thumbprint, Guid App);

    // Kennungen, mit denen sich Programme bei http.sys eintragen.
    private static readonly Dictionary<Guid, string> Apps = new()
    {
        [new("ba195980-cd49-458b-9e23-c84ee0adcd75")] = "VPN (SSTP)", [new("5d89a20c-beab-4389-9447-324788eb944a")] = "AD FS: Anmeldung", [new("afebb9ad-9b97-4a91-9ab5-daf4d59122f6")] = "WinRM: Fernverwaltung",
    };

    [SupportedOSPlatform("windows")]
    public static List<CertificateDto> Add(List<CertificateDto> list)
    {
        if (list.Count == 0) return list;
        var uses = new List<(string Thumbprint, string Use)>();
        var complete = true;
        void Try(string what, Action read)
        {
            // Fehlt nur eine der Quellen, ist der Rest trotzdem richtig.
            try { read(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or XmlException or InvalidOperationException or TimeoutException) { complete = false; VerboseLog.Step("Zertifikate", $"{what} nicht gelesen: {ex.Message}"); }
        }
        Try("Bindungen", () => uses.AddRange(Web(Config(), Bindings())));
        Try("Remotedesktop", () => uses.AddRange(Desktop(list)));
        Try("SQL Server", () => uses.AddRange(Sql()));
        Try("Exchange", () => uses.AddRange(Exchange()));
        // Der Verbindungsbroker merkt sich seine Zertifikate zum Anmelden und Signieren in seiner eigenen Datenbank. Ohne Fund heißt es dort deshalb „unbekannt“, nicht „unbenutzt“ (ab 0.102.0).
        Try("Verbindungsbroker", () => { using var broker = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tssdis"); complete &= broker is null; });
        return Apply(list, uses, RenewTool(), complete, Environment.MachineName);
    }

    /// <param name="tool">Programm auf dem Gerät, das Zertifikate selbst erneuert.</param>
    /// <param name="complete">Alle Quellen ließen sich lesen. Sonst heißt „nichts gefunden“ nur „unbekannt“.</param>
    /// <param name="computer">Name des Geräts. Sein eigenes Zertifikat nimmt Windows von selbst für LDAPS, WLAN und VPN, ohne dass es irgendwo eingetragen ist.</param>
    internal static List<CertificateDto> Apply(IEnumerable<CertificateDto> list, IEnumerable<(string Thumbprint, string Use)> uses, string? tool, bool complete, string computer, DateTimeOffset? now = null)
    {
        var by = uses.Where(u => u.Thumbprint.Length > 0).ToLookup(u => u.Thumbprint, u => u.Use, StringComparer.OrdinalIgnoreCase);
        return [.. list.Select(c =>
        {
            var found = by[c.Thumbprint].Distinct().Order(StringComparer.OrdinalIgnoreCase).Take(20).ToList();
            var (renew, note) = Renewal(c, tool, now ?? DateTimeOffset.UtcNow);
            var known = found.Count > 0 || complete && (c.Issuer == c.Subject || !c.Subject.Split('.')[0].Equals(computer, StringComparison.OrdinalIgnoreCase));
            return c with { Uses = known ? found : null, Renew = renew, RenewNote = note };
        })];
    }

    /// <summary>Öffentliche Ausgabestellen mit kurzer Laufzeit gibt es nur mit einem Programm, das sie erneuert. Ist nur noch ein Viertel der Zeit übrig, hat das mehrfach nicht geklappt.</summary>
    private static (string? Renew, string? Note) Renewal(CertificateDto c, string? tool, DateTimeOffset now)
    {
        // Das eigene Zertifikat vom Remotedesktop stellt Windows von selbst neu aus.
        if (c.Store == "Remotedesktop" && c.Issuer == c.Subject) return (CertificateRenew.Auto, null);
        var life = c.To - c.From;
        if (tool is null || c.Ca == true || c.Issuer == c.Subject || life > TimeSpan.FromDays(100)) return (null, null);
        return c.To - now >= life / 4 ? (CertificateRenew.Auto, null) : (CertificateRenew.Failed, $"{tool} hat es nicht rechtzeitig erneuert. Den Grund nennt sein Protokoll.");
    }

    [SupportedOSPlatform("windows")]
    private static string? RenewTool()
    {
        using var certify = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Certify.Service");
        if (certify is not null) return "Certify The Web";
        try { return new DirectoryInfo(Path.Combine(Environment.SystemDirectory, "Tasks")).EnumerateFiles("win-acme*").Any() ? "win-acme" : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    // ---- http.sys und IIS ----
    [SupportedOSPlatform("windows")]
    private static List<Binding> Bindings()
    {
        var found = new List<Binding>();
        foreach (var part in new[] { "SslBindingInfo", "SslSniBindingInfo" })
        {
            using var root = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\HTTP\Parameters\{part}");
            foreach (var address in root?.GetSubKeyNames() ?? [])
            {
                using var entry = root!.OpenSubKey(address);
                if (entry?.GetValue("SslCertHash") is byte[] { Length: > 0 } hash) found.Add(new(address, Convert.ToHexString(hash), entry.GetValue("AppId") is byte[] { Length: 16 } app ? new(app) : Guid.Empty));
            }
        }
        return found;
    }

    private static string? Config()
    {
        var path = Path.Combine(Environment.SystemDirectory, "inetsrv", "config", "applicationHost.config");
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    /// <param name="config">applicationHost.config, null = kein IIS.</param>
    internal static IEnumerable<(string Thumbprint, string Use)> Web(string? config, IReadOnlyList<Binding> bindings)
    {
        var sites = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var site in config is null ? [] : XDocument.Parse(config).Descendants("sites").Elements("site"))
            foreach (var b in site.Descendants("binding").Where(b => (string?)b.Attribute("protocol") == "https"))
            {
                // „*:443:www.example.com“, bei IPv6 „[::1]:443:“.
                if (Address().Match((string?)b.Attribute("bindingInformation") ?? "") is not { Success: true } m) continue;
                var (ip, port, host) = (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value);
                foreach (var key in new[] { $"{host}:{port}", $"{(ip is "*" or "" ? "0.0.0.0" : ip)}:{port}" }.Where(k => k[0] != ':'))
                    (sites.TryGetValue(key, out var names) ? names : sites[key] = []).Add((string?)site.Attribute("name") ?? "");
            }
        foreach (var b in bindings)
        {
            if (Apps.TryGetValue(b.App, out var app)) yield return (b.Thumbprint, app);
            else if (sites.TryGetValue(b.Address, out var names)) foreach (var name in names.Distinct()) yield return (b.Thumbprint, $"IIS: {name}");
            else yield return (b.Thumbprint, $"Windows: Port {b.Address[(b.Address.LastIndexOf(':') + 1)..]}");
        }
    }
    [GeneratedRegex(@"^(.*):(\d+):(.*)$")] private static partial Regex Address();

    // ---- Remotedesktop ----
    [SupportedOSPlatform("windows")]
    private static IEnumerable<(string, string)> Desktop(IEnumerable<CertificateDto> list)
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp");
        // Ohne eigenes Zertifikat nimmt Windows das jüngste, das es sich selbst ausgestellt hat.
        var used = key?.GetValue("SSLCertificateSHA1Hash") is byte[] { Length: 20 } hash ? Convert.ToHexString(hash) : list.Where(c => c.Store == "Remotedesktop").MaxBy(c => c.From)?.Thumbprint;
        return used is null ? [] : [(used, "Remotedesktop")];
    }

    // ---- SQL Server ----
    [SupportedOSPlatform("windows")]
    private static List<(string, string)> Sql()
    {
        const string Root = @"SOFTWARE\Microsoft\Microsoft SQL Server";
        var found = new List<(string, string)>();
        using var names = Registry.LocalMachine.OpenSubKey($@"{Root}\Instance Names\SQL");
        foreach (var name in names?.GetValueNames() ?? [])
        {
            using var net = Registry.LocalMachine.OpenSubKey($@"{Root}\{names!.Text(name)}\MSSQLServer\SuperSocketNetLib");
            if (net?.Text("Certificate") is { Length: 40 } hash) found.Add((hash, $"SQL Server: {name}"));
        }
        return found;
    }

    // ---- Exchange ----
    private const string ExchangeScript = """
        Add-PSSnapin Microsoft.Exchange.Management.PowerShell.SnapIn
        Get-ExchangeCertificate -Server $env:COMPUTERNAME | ForEach-Object { "$($_.Thumbprint)|$($_.Services)" }
        "$((Get-AuthConfig).CurrentCertificateThumbprint)|Auth"
        """;

    [SupportedOSPlatform("windows")]
    private static List<(string, string)> Exchange()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\MSExchangeTransport");
        if (key is null) return [];
        var r = PowerShellRunner.RunAsync(ExchangeScript, timeout: TimeSpan.FromSeconds(90)).GetAwaiter().GetResult();
        // Exchange hat immer Zertifikate. Kommt keines zurück, hat die Abfrage nicht geklappt.
        return r.ExitCode == 0 && ParseExchange(r.Output) is { Count: > 0 } found ? found : throw new InvalidOperationException(r.Error);
    }

    /// <summary>Je Zeile „Fingerabdruck|IIS, SMTP“.</summary>
    internal static List<(string Thumbprint, string Use)> ParseExchange(string output)
        => [.. output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('|')).Where(p => p.Length == 2)
            .SelectMany(p => p[1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(s => s switch { "SMTP" => "Exchange: Mailversand und Empfang", "Auth" => "Exchange: Anmeldung zwischen Servern", "IIS" => "Exchange: Outlook und Webdienste", "IMAP" => "Exchange: IMAP", "POP" => "Exchange: POP3", "UM" or "UMCallRouter" => "Exchange: Telefonie", "Federation" => "Exchange: Verbund", _ => "" })
                .Where(s => s.Length > 0).Select(s => (p[0], s)))];
}
