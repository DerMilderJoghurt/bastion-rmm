using System.Globalization;
using System.Net;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform.Inventory;

internal static class MacSystem
{
    // ---- Sicherheit ----
    public static List<SystemFactDto> Security()
    {
        var list = new List<SystemFactDto>();
        void Switch(string name, string output, string on, string off, bool bad)
        {
            if (output.Contains(on, StringComparison.OrdinalIgnoreCase)) list.Add(new(name, "An", "ok"));
            else if (output.Contains(off, StringComparison.OrdinalIgnoreCase)) list.Add(new(name, "Aus", bad ? "bad" : "warn"));
        }
        Switch("FileVault", SystemTool.Run("/usr/bin/fdesetup", "status"), "FileVault is On", "FileVault is Off", false);
        Switch("Systemintegritätsschutz (SIP)", SystemTool.Run("/usr/bin/csrutil", "status"), "status: enabled", "status: disabled", true);
        Switch("Gatekeeper", SystemTool.Run("/usr/sbin/spctl", "--status"), "assessments enabled", "assessments disabled", true);
        var remote = SystemTool.Run("/usr/sbin/systemsetup", "-getremotelogin");
        if (remote.Contains(": On", StringComparison.OrdinalIgnoreCase)) list.Add(new("Entfernte Anmeldung (SSH)", "An"));
        else if (remote.Contains(": Off", StringComparison.OrdinalIgnoreCase)) list.Add(new("Entfernte Anmeldung (SSH)", "Aus", "ok"));
        return list;
    }

    // ---- Routen ----
    public static List<RouteDto> Routes() => ParseRoutes(SystemTool.Run("/usr/sbin/netstat", "-rn", "-f", "inet"));

    internal static List<RouteDto> ParseRoutes(string text)
    {
        var list = new List<RouteDto>();
        foreach (var p in text.Split('\n').SkipWhile(l => !l.StartsWith("Destination", StringComparison.Ordinal)).Skip(1).Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length >= 4))
        {
            // H = einzelner Rechner, m = Multicast, L = aus der ARP-Tabelle.
            if (p[2].Contains('H') || p[2].Contains('m') || p[0].StartsWith("127", StringComparison.Ordinal) || p[0].StartsWith("224.", StringComparison.Ordinal) || p[0].StartsWith("255.", StringComparison.Ordinal)) continue;
            list.Add(new(Target(p[0]), IPAddress.TryParse(p[1], out _) ? p[1] : null, p[3], null));
        }
        return list;
    }

    /// <summary>macOS kürzt: „192.168.1“ steht für 192.168.1.0/24, „10/8“ für 10.0.0.0/8.</summary>
    internal static string Target(string text)
    {
        if (text == "default") return "0.0.0.0/0";
        var parts = text.Split('/');
        var octets = parts[0].Split('.');
        return $"{string.Join('.', octets.Concat(Enumerable.Repeat("0", Math.Max(0, 4 - octets.Length))))}/{(parts.Length > 1 ? parts[1] : (octets.Length * 8).ToString(CultureInfo.InvariantCulture))}";
    }

    // ---- Ports ----
    public static List<OpenPortDto> Ports()
        => [.. ParseLsof(SystemTool.Run("/usr/sbin/lsof", "-nP", "-iTCP", "-sTCP:LISTEN", "-F", "cn"), "TCP"), .. ParseLsof(SystemTool.Run("/usr/sbin/lsof", "-nP", "-iUDP", "-F", "cn"), "UDP")];

    internal static List<OpenPortDto> ParseLsof(string text, string protocol)
    {
        var list = new List<OpenPortDto>();
        string? name = null;
        foreach (var line in text.Split('\n').Where(l => l.Length > 1))
        {
            if (line[0] == 'c') { name = line[1..]; continue; }
            if (line[0] != 'n' || line.Contains("->", StringComparison.Ordinal)) continue;
            var at = line.LastIndexOf(':');
            if (at < 1 || !int.TryParse(line[(at + 1)..], out var port)) continue;
            var address = line[1..at].Trim('[', ']');
            list.Add(address == "*" ? new(protocol, port, "Alle", false, name) : IPAddress.TryParse(address, out var ip) ? SystemInventory.Port(protocol, ip, port, name) : new(protocol, port, address, false, name));
        }
        return list;
    }

    // ---- Freigaben ----
    public static List<ShareDto> Shares() => ParseSharing(SystemTool.Run("/usr/sbin/sharing", "-l"));

    internal static List<ShareDto> ParseSharing(string text)
    {
        var list = new List<ShareDto>();
        string? name = null;
        foreach (var line in text.Split('\n'))
        {
            if (line.StartsWith("name:", StringComparison.Ordinal)) name = line[5..].Trim();
            else if (line.StartsWith("path:", StringComparison.Ordinal) && name is not null) { list.Add(new(name, line[5..].Trim(), "SMB", null, false)); name = null; }
        }
        return list;
    }

    // ---- Treiber (Systemerweiterungen), Zertifikate, Abstürze ----
    public static List<DriverDto> Drivers() => ParseExtensions(SystemTool.Run("/usr/bin/systemextensionsctl", "list"));

    /// <summary>„*  *  TEAMID  com.beispiel.vpn (1.2.3/45)  Beispiel VPN  [activated enabled]“</summary>
    internal static List<DriverDto> ParseExtensions(string text)
    {
        var list = new List<DriverDto>();
        var group = "";
        foreach (var line in text.Split('\n'))
        {
            if (line.StartsWith("--- ", StringComparison.Ordinal)) { group = line[4..].Split(' ')[0].Split('.')[^1]; continue; }
            var p = line.Split('\t', StringSplitOptions.TrimEntries);
            if (p.Length < 6 || p[0] == "enabled") continue;
            var id = p[3].Split(" (", 2);
            list.Add(new(p[4].Length > 0 ? p[4] : id[0], id[0], id.Length > 1 ? id[1].TrimEnd(')').Split('/')[0] : null, null, group switch { "network_extension" => "Netzwerk", "endpoint_security" => "Sicherheit", "driver_extension" => "Treiber", _ => group }));
        }
        return list;
    }

    public static List<CertificateDto> Certificates()
    {
        var list = new List<CertificateDto>();
        foreach (var cert in SystemInventory.ParsePem(SystemTool.Run("/usr/bin/security", "find-certificate", "-a", "-p", "/Library/Keychains/System.keychain"), 200)) using (cert) list.Add(SystemInventory.Certificate(cert, "System-Schlüsselbund", null));
        return list;
    }

    /// <summary>Das Protokoll von macOS zu durchsuchen dauert Minuten. Stattdessen die Absturzberichte der letzten Tage, nur Name und Zeit.</summary>
    public static List<SystemEventDto> Events()
    {
        const string Folder = "/Library/Logs/DiagnosticReports";
        var since = DateTime.UtcNow.AddDays(-SystemInventory.EventDays);
        return !Directory.Exists(Folder) ? [] : new DirectoryInfo(Folder).EnumerateFiles().Where(f => f.Extension is ".ips" or ".panic" or ".crash" or ".hang" or ".spin" && f.LastWriteTimeUtc > since).Take(SystemInventory.EventLimit)
            .Select(f => new SystemEventDto(new DateTimeOffset(f.LastWriteTimeUtc), f.Extension == ".panic" ? "critical" : f.Extension is ".ips" or ".crash" ? "error" : "warning", "Absturzberichte", Program(f.Name), null,
                f.Extension switch { ".panic" => "Das System ist abgestürzt (Kernel Panic).", ".ips" or ".crash" => "Das Programm ist abgestürzt.", _ => "Das Programm hat nicht reagiert oder zu viel Leistung gebraucht." }, 1)).ToList();
    }

    /// <summary>„Safari-2026-12-24-101530.ips“ → „Safari“.</summary>
    internal static string Program(string file) => System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(file), @"[-_]\d{4}-\d{2}-\d{2}.*$", "");
}
