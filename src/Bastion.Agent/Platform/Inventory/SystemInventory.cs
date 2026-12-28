using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform.Inventory;

/// <summary>
/// Reiter „System“ (ab 0.78.0). Jeder Teil steht für sich: Fehlt einer oder dauert er zu lange, kommen die übrigen trotzdem.
/// Kennwörter, private Schlüssel und Inhalte von Dateien gehören nicht dazu.
/// </summary>
public static class SystemInventory
{
    private const int MaxRows = 500, MaxHosts = 200, MaxMessage = 500;
    /// <summary>So lange zurück und so viele Einträge liest Bastion aus dem Ereignisprotokoll.</summary>
    internal const int EventDays = 7, EventLimit = 1000, EventGroups = 100;

    /// <summary>Eine Angabe ließ sich nicht lesen, der Bereich kommt trotzdem (Name, Grund).</summary>
    internal static Action<string, string>? Notice { get; set; }

    /// <summary>Wie <see cref="Notice"/>, und dem Bereich fehlt dadurch etwas: Der Server behält vorerst den vorigen Stand (ab 0.80.1).</summary>
    internal static void Missing(string what, string why) { Gaps.Note(); Notice?.Invoke(what, why); }

    /// <summary>Ein Bereich ist noch nicht fertig, z. B. weil Ordner noch gezählt werden: Das nächste Inventar liest ihn wieder.</summary>
    internal static Action<string>? Again { get; set; }

    /// <summary>Ein Bereich wurde außerhalb des Inventars frisch gelesen (Art, JSON): Das nächste Inventar soll keinen älteren Stand schicken.</summary>
    internal static Action<string, string>? Fresh { get; set; }

    /// <summary>Alles auf einmal für „Live abfragen“, sonst nur eine Art.</summary>
    public static AgentActionResult List(string? kind)
    {
        var wanted = string.IsNullOrEmpty(kind) ? AgentActions.SystemKinds : AgentActions.SystemKinds.Contains(kind) ? [kind] : [];
        if (wanted.Count == 0) return new(false, "Diesen Bereich kennt der Agent nicht.");
        var result = new Dictionary<string, JsonElement>();
        var partial = new List<string>();
        string? error = null;
        foreach (var k in wanted)
            try
            {
                var (json, gap) = Gaps.Watch(() => Collect(k));
                if (json is null) continue;
                result[k] = JsonDocument.Parse(json).RootElement;
                if (gap) partial.Add(k); else Fresh?.Invoke(k, json);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { error = ex.Message; }
        return result.Count == 0 ? new(false, error ?? "Das gibt es auf diesem Gerät nicht.") : new(true, "", JsonSerializer.Serialize(result, JsonSerializerOptions.Web), partial.Count > 0 ? partial : null);
    }

    /// <returns>JSON oder null, wenn es den Bereich auf diesem System nicht gibt.</returns>
    public static string? Collect(string kind) => kind switch
    {
        AgentActions.SystemSecurity => Write(OperatingSystem.IsWindows() ? WindowsSystem.Security() : OperatingSystem.IsLinux() ? LinuxSystem.Security() : OperatingSystem.IsMacOS() ? MacSystem.Security() : null),
        AgentActions.SystemNetwork => Write(Network()),
        AgentActions.SystemPorts => Rows(OperatingSystem.IsWindows() ? WindowsPorts.List() : OperatingSystem.IsLinux() ? LinuxSystem.Ports() : OperatingSystem.IsMacOS() ? MacSystem.Ports() : null, Ports),
        AgentActions.SystemShares => Rows(OperatingSystem.IsWindows() ? WindowsSystem.Shares() : OperatingSystem.IsLinux() ? LinuxSystem.Shares() : OperatingSystem.IsMacOS() ? MacSystem.Shares() : null, s => s.OrderBy(x => x.Hidden).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)),
        AgentActions.SystemPrinters => Rows(OperatingSystem.IsWindows() ? WindowsSystem.Printers() : Cups.Printers(), p => p.OrderByDescending(x => x.Default).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)),
        AgentActions.SystemDrivers => Rows(OperatingSystem.IsWindows() ? WindowsSystem.Drivers() : OperatingSystem.IsMacOS() ? MacSystem.Drivers() : null, d => d.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Version, StringComparer.Ordinal)),
        AgentActions.SystemCertificates => Rows(OperatingSystem.IsWindows() ? WindowsSystem.Certificates() : OperatingSystem.IsLinux() ? LinuxSystem.Certificates() : OperatingSystem.IsMacOS() ? MacSystem.Certificates() : null,
            c => c.DistinctBy(x => (x.Thumbprint, x.Store)).OrderBy(x => x.To).ThenBy(x => x.Thumbprint, StringComparer.Ordinal)),
        AvArea.Area => Write(AntivirusCollector.Collect()),
        _ when SystemAreas.Find(kind) is not null => Areas.Collect(kind),
        AgentActions.SystemEvents => Rows(OperatingSystem.IsWindows() ? WindowsSystem.Events() : OperatingSystem.IsLinux() ? LinuxSystem.Events() : OperatingSystem.IsMacOS() ? MacSystem.Events() : null, Group),
        _ => null,
    };

    private static string? Write<T>(T? value) where T : class => value is null ? null : JsonSerializer.Serialize(value, CleanTextConverter.Web);
    private static string? Rows<T>(IEnumerable<T>? rows, Func<IEnumerable<T>, IEnumerable<T>> order) where T : class => rows is null ? null : Write(order(rows).Take(MaxRows).ToList());

    // ---- Netzwerk ----
    internal static IEnumerable<RouteDto> Routes()
        => OperatingSystem.IsWindows() ? WindowsSystem.Routes() : OperatingSystem.IsLinux() ? LinuxSystem.Routes() : OperatingSystem.IsMacOS() ? MacSystem.Routes() : [];

    private static SystemNetworkDto Network()
    {
        var up = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
            .Select(n => { try { return n.GetIPProperties(); } catch (System.Net.NetworkInformation.NetworkInformationException) { return null; } }).OfType<System.Net.NetworkInformation.IPInterfaceProperties>().ToList();
        // Windows trägt bei Adaptern ohne eigenen DNS-Server fec0:0:0:ffff::1 bis ::3 ein.
        var dns = up.SelectMany(p => { try { return p.DnsAddresses.AsEnumerable(); } catch (PlatformNotSupportedException) { return []; } }).Select(a => a.ToString().Split('%')[0])
            .Where(a => !a.StartsWith("fec0:0:0:ffff::", StringComparison.OrdinalIgnoreCase)).Distinct().Take(16).ToList();
        List<string> suffixes;
        try { suffixes = up.Select(p => p.DnsSuffix).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).Take(16).ToList(); } catch (PlatformNotSupportedException) { suffixes = []; }
        var routes = Routes().Distinct().OrderBy(r => r.Target is "0.0.0.0/0" or "::/0" ? 0 : 1).ThenBy(r => r.Target, StringComparer.Ordinal).ThenBy(r => r.Metric).Take(MaxRows).ToList();
        var hosts = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts") : "/etc/hosts";
        return new(dns, suffixes, OperatingSystem.IsWindows() ? WindowsSystem.Proxy() : null, routes, File.Exists(hosts) ? ParseHosts(File.ReadAllText(hosts)) : []);
    }

    /// <summary>Einträge der Datei hosts, ohne die üblichen für das Gerät selbst.</summary>
    internal static List<HostEntryDto> ParseHosts(string text)
        => text.Split('\n').Select(l => l.Split('#')[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length > 1 && IPAddress.TryParse(p[0], out var ip)
                && !(IPAddress.IsLoopback(ip) && p.Skip(1).All(n => n.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) || n.StartsWith("ip6-", StringComparison.Ordinal) || string.Equals(n, Environment.MachineName, StringComparison.OrdinalIgnoreCase)))
                && !p[0].StartsWith("ff0", StringComparison.OrdinalIgnoreCase) && !p[0].StartsWith("fe00", StringComparison.OrdinalIgnoreCase) && p[0] != "255.255.255.255")
            .Select(p => new HostEntryDto(p[0], string.Join(' ', p.Skip(1)))).Take(MaxHosts).ToList();

    // ---- Offene Ports ----
    /// <summary>IPv4 und IPv6 desselben Programms zusammen. Die Ports, die Windows jedem ausgehenden UDP-Gespräch gibt, sind keine offenen Dienste.</summary>
    internal static IEnumerable<OpenPortDto> Ports(IEnumerable<OpenPortDto> ports)
        => ports.Where(p => p.Protocol != "UDP" || p.Port < 49152).GroupBy(p => (p.Protocol, p.Port, p.Process)).Select(g =>
        {
            var all = g.Any(p => p.Address == "Alle");
            var addresses = g.Select(p => p.Address).Distinct().Order(StringComparer.Ordinal).ToList();
            return g.First() with { Address = all ? "Alle" : string.Join(", ", addresses.Take(4)) + (addresses.Count > 4 ? $" und {addresses.Count - 4} weitere" : ""), Local = g.All(p => p.Local) };
        }).OrderBy(p => p.Port).ThenBy(p => p.Protocol, StringComparer.Ordinal);

    internal static OpenPortDto Port(string protocol, IPAddress address, int port, string? process)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return new(protocol, port, address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ? "Alle" : address.ToString().Split('%')[0], IPAddress.IsLoopback(address), process);
    }

    // ---- Zertifikate ----
    internal static CertificateDto Certificate(X509Certificate2 cert, string store, bool? hasKey)
    {
        string? names = null;
        if (cert.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault() is { } alt)
            names = string.Join(", ", alt.EnumerateDnsNames().Concat(alt.EnumerateIPAddresses().Select(a => a.ToString())).Take(30)) is { Length: > 0 } list ? list : null;
        return new(Name(cert.GetNameInfo(X509NameType.SimpleName, false), cert.Subject), Name(cert.GetNameInfo(X509NameType.SimpleName, true), cert.Issuer), new DateTimeOffset(cert.NotBefore).ToUniversalTime(), new DateTimeOffset(cert.NotAfter).ToUniversalTime(),
            cert.Thumbprint, store, hasKey, names, Ca: cert.Extensions.OfType<X509BasicConstraintsExtension>().Any(x => x.CertificateAuthority) ? true : null, Key: KeyKind(cert));
        static string Name(string simple, string full) => simple.Length > 0 ? simple : full.Length > 0 ? full : "Ohne Namen";
    }

    /// <summary>Art und Länge des öffentlichen Schlüssels.</summary>
    private static string? KeyKind(X509Certificate2 cert)
    {
        try
        {
            using var rsa = cert.GetRSAPublicKey();
            if (rsa is not null) return $"RSA {rsa.KeySize}";
            using var ec = cert.GetECDsaPublicKey();
            return ec is null ? null : $"ECDSA {ec.KeySize}";
        }
        catch (CryptographicException) { return null; }
    }

    /// <summary>Alle Zertifikate in einem PEM-Text. Private Schlüssel darin bleiben unbeachtet.</summary>
    internal static IEnumerable<X509Certificate2> ParsePem(string text, int max)
    {
        const string Begin = "-----BEGIN CERTIFICATE-----", End = "-----END CERTIFICATE-----";
        for (int at = 0, n = 0; n < max; n++)
        {
            var from = text.IndexOf(Begin, at, StringComparison.Ordinal);
            var to = from < 0 ? -1 : text.IndexOf(End, from, StringComparison.Ordinal);
            if (to < 0) yield break;
            at = to + End.Length;
            X509Certificate2? cert = null;
            try { cert = X509Certificate2.CreateFromPem(text.AsSpan(from, at - from)); } catch (CryptographicException) { }
            if (cert is not null) yield return cert;
        }
    }

    // ---- Ereignisse ----
    /// <summary>Dieselbe Meldung oft hintereinander ist eine Zeile. Zuerst das Neueste.</summary>
    internal static IEnumerable<SystemEventDto> Group(IEnumerable<SystemEventDto> events)
        => events.GroupBy(e => (e.Log, e.Source, e.Id, e.Level, e.Id is null ? Shape(e.Message) : "")).Select(g => g.MaxBy(e => e.Last)! with { Count = g.Sum(e => e.Count) })
            .OrderByDescending(e => e.Last).Take(EventGroups).Select(e => e with { Message = e.Message.Length > MaxMessage ? e.Message[..MaxMessage] + "…" : e.Message });

    /// <summary>Ohne Zahlen, damit wechselnde Prozessnummern und Zeiten nicht als eigene Meldung zählen.</summary>
    internal static string Shape(string message) => new([.. message.Take(80).Where(c => !char.IsAsciiHexDigit(c))]);
}

/// <summary>Drucker unter Linux und macOS.</summary>
internal static class Cups
{
    public static IReadOnlyList<PrinterDto>? Printers()
    {
        if (!File.Exists("/usr/bin/lpstat")) return null;
        // Ohne laufenden Druckdienst nennt lpstat gar keine Drucker.
        if (SystemTool.Run("/usr/bin/lpstat", "-r").Contains("not running", StringComparison.Ordinal)) Gaps.Note();
        var list = Parse(SystemTool.Run("/usr/bin/lpstat", "-p"), SystemTool.Run("/usr/bin/lpstat", "-v"), SystemTool.Run("/usr/bin/lpstat", "-d"));
        var jobs = SystemTool.Run("/usr/bin/lpstat", "-o").Split('\n').Select(l => l.Split(' ')[0]).Where(j => j.Contains('-')).GroupBy(j => j[..j.LastIndexOf('-')]).ToDictionary(g => g.Key, g => g.Count());
        return list.Select(p => With(p, SystemTool.Run("/usr/bin/lpoptions", "-p", p.Name)) with { Jobs = jobs.GetValueOrDefault(p.Name) }).ToList();
    }

    /// <summary>Ergänzt Treiber, Standort, Beschreibung und Freigabe aus „lpoptions“: printer-info='Empfang vorne' printer-is-shared=true …</summary>
    internal static PrinterDto With(PrinterDto p, string options)
    {
        var values = new Dictionary<string, string>();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(options, """([\w-]+)=(?:'((?:[^'\\]|\\.)*)'|((?:[^\s\\]|\\.)*))"""))
            values[m.Groups[1].Value] = System.Text.RegularExpressions.Regex.Replace(m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value, @"\\(.)", "$1");
        string? Of(string key) => values.GetValueOrDefault(key)?.Trim() is { Length: > 0 } v ? v : null;
        var shared = Of("printer-is-shared") == "true";
        return p with { Driver = Of("printer-make-and-model"), Shared = shared, ShareName = shared ? p.Name : null, Location = Of("printer-location"), Comment = Of("printer-info"), Address = Bastion.Agent.Actions.PrinterActions.Host(p.Port), Paused = p.Status == "Angehalten" ? true : null };
    }

    internal static List<PrinterDto> Parse(string printers, string devices, string standard)
    {
        var ports = devices.Split('\n').Where(l => l.StartsWith("device for ", StringComparison.Ordinal)).Select(l => l["device for ".Length..].Split(':', 2)).Where(p => p.Length == 2).GroupBy(p => p[0]).ToDictionary(g => g.Key, g => Clean(g.First()[1].Trim()));
        var normal = standard.Split(':', 2) is [_, var name] ? name.Trim() : null;
        return printers.Split('\n').Where(l => l.StartsWith("printer ", StringComparison.Ordinal)).Select(l => l["printer ".Length..].Split(' ', 2)).Where(p => p.Length == 2)
            .Select(p => new PrinterDto(p[0], null, ports.GetValueOrDefault(p[0]), p[0] == normal, false, p[1].Contains("disabled", StringComparison.Ordinal) ? "Angehalten" : p[1].Contains("now printing", StringComparison.Ordinal) ? "Druckt" : "Bereit")).ToList();
    }

    /// <summary>In der Adresse eines Druckers können Anmeldedaten stehen.</summary>
    internal static string Clean(string uri)
    {
        var scheme = uri.IndexOf("://", StringComparison.Ordinal);
        if (scheme < 0) return uri;
        var end = uri.IndexOf('/', scheme + 3);
        var at = uri.LastIndexOf('@', (end < 0 ? uri.Length : end) - 1);
        return at > scheme ? uri[..(scheme + 3)] + uri[(at + 1)..] : uri;
    }
}

internal static class SystemTool
{
    /// <summary>Ausgabe eines Programms in Englisch, leer bei Fehlern. Bricht nach 20 Sekunden ab, dann fehlt dem Bereich etwas.</summary>
    public static string Run(string file, params string[] args)
    {
        if (!File.Exists(file)) return "";
        var psi = new System.Diagnostics.ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["LC_ALL"] = "C";
        using var p = Bastion.Agent.Actions.VerboseLog.Start(psi);
        if (p is null) { Gaps.Note(); return ""; }
        var output = p.StandardOutput.ReadToEndAsync();
        _ = p.StandardError.ReadToEndAsync();
        if (p.WaitForExit(20_000))
        {
            if (Gaps.Killed(p.ExitCode)) Gaps.Note();
            return output.GetAwaiter().GetResult();
        }
        Gaps.Note();
        try { p.Kill(true); } catch (InvalidOperationException) { }
        return "";
    }
}
