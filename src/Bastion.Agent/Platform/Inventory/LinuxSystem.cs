using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform.Inventory;

internal static class LinuxSystem
{
    private static string Read(string path) { try { return File.Exists(path) ? File.ReadAllText(path).Trim() : ""; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; } }

    // ---- Sicherheit ----
    public static List<SystemFactDto> Security()
    {
        var uefi = Directory.Exists("/sys/firmware/efi");
        var list = new List<SystemFactDto> { new("Startart", uefi ? "UEFI" : "BIOS") };
        // Die ersten vier Bytes sind Attribute, danach steht der Wert.
        try
        {
            if (uefi && Directory.Exists("/sys/firmware/efi/efivars") && Directory.EnumerateFiles("/sys/firmware/efi/efivars", "SecureBoot-*").FirstOrDefault() is { } file && File.ReadAllBytes(file) is { Length: >= 5 } bytes)
                list.Add(bytes[4] == 1 ? new("Secure Boot", "An", "ok") : new("Secure Boot", "Aus", "warn"));
            else if (!uefi) list.Add(new("Secure Boot", "Nicht möglich ohne UEFI"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var tpm = Directory.Exists("/sys/class/tpm/tpm0");
        list.Add(new("TPM", !tpm ? "Nicht vorhanden" : Read("/sys/class/tpm/tpm0/tpm_version_major") is { Length: > 0 } v ? $"Vorhanden, Version {v}" : "Vorhanden", tpm ? "ok" : null));
        var selinux = Read("/sys/fs/selinux/enforce");
        var armor = Read("/sys/module/apparmor/parameters/enabled") == "Y";
        list.Add(selinux.Length > 0 ? new("SELinux", selinux == "1" ? "Erzwingend" : "Nur Protokoll", selinux == "1" ? "ok" : "warn") : new("AppArmor", armor ? "An" : "Aus", armor ? "ok" : null));
        if (Read("/etc/ssh/sshd_config") is { Length: > 0 } ssh)
        {
            // Zusatzdateien stehen oben in der Datei und gehen deshalb vor, die erste Angabe zählt.
            var parts = Directory.Exists("/etc/ssh/sshd_config.d") ? Directory.EnumerateFiles("/etc/ssh/sshd_config.d", "*.conf").Order(StringComparer.Ordinal).Select(Read) : [];
            list.AddRange(Ssh(string.Join('\n', parts.Append(ssh))));
        }
        if (File.Exists("/usr/bin/unattended-upgrade") || File.Exists("/usr/bin/unattended-upgrades"))
        {
            var auto = Read("/etc/apt/apt.conf.d/20auto-upgrades").Split('\n').Any(l => l.Contains("Unattended-Upgrade", StringComparison.Ordinal) && l.Contains("\"1\"", StringComparison.Ordinal));
            list.Add(new("Automatische Sicherheitsupdates", auto ? "An" : "Aus", auto ? "ok" : null));
        }
        return list;
    }

    internal static List<SystemFactDto> Ssh(string config)
    {
        string? First(string key) => config.Split('\n').TakeWhile(l => !l.TrimStart().StartsWith("Match ", StringComparison.OrdinalIgnoreCase)).Select(l => l.Split('#')[0].Split([' ', '\t', '='], 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .FirstOrDefault(p => p.Length == 2 && string.Equals(p[0], key, StringComparison.OrdinalIgnoreCase))?[1].ToLowerInvariant();
        var root = First("PermitRootLogin") ?? "prohibit-password";
        var password = (First("PasswordAuthentication") ?? "yes") == "yes";
        return
        [
            root switch { "yes" => new("SSH, Anmeldung als root", password ? "Mit Kennwort erlaubt" : "Erlaubt", password ? "warn" : null), "no" => new("SSH, Anmeldung als root", "Gesperrt", "ok"), _ => new("SSH, Anmeldung als root", "Nur mit Schlüssel", "ok") },
            new("SSH, Anmeldung mit Kennwort", password ? "Erlaubt" : "Gesperrt", password ? null : "ok"),
        ];
    }

    // ---- Routen ----
    public static List<RouteDto> Routes() => [.. ParseRoutes(Read("/proc/net/route")), .. ParseRoutes6(Read("/proc/net/ipv6_route"))];

    internal static List<RouteDto> ParseRoutes(string text)
    {
        static IPAddress Ip(string hex) => new(BitConverter.GetBytes(uint.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
        var list = new List<RouteDto>();
        foreach (var p in text.Split('\n').Skip(1).Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length >= 8 && p[1].Length == 8))
        {
            var bits = System.Numerics.BitOperations.PopCount(uint.Parse(p[7], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            list.Add(new($"{Ip(p[1])}/{bits}", p[2] == "00000000" ? null : Ip(p[2]).ToString(), p[0], int.TryParse(p[6], out var m) ? m : null));
        }
        return list;
    }

    internal static List<RouteDto> ParseRoutes6(string text)
    {
        static IPAddress Ip(string hex) => new(Convert.FromHexString(hex));
        var list = new List<RouteDto>();
        foreach (var p in text.Split('\n').Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length >= 10 && p[0].Length == 32))
        {
            var bits = int.Parse(p[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            // Ohne die Einträge für eigene Adressen, Multicast und verworfene Netze.
            if (p[9] == "lo" || bits == 128 || p[0].StartsWith("ff", StringComparison.Ordinal) || p[0].StartsWith("fe80", StringComparison.Ordinal)) continue;
            var next = Ip(p[4]);
            list.Add(new($"{Ip(p[0])}/{bits}", next.Equals(IPAddress.IPv6Any) ? null : next.ToString(), p[9], uint.TryParse(p[5], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var m) && m < int.MaxValue ? (int)m : null));
        }
        return list;
    }

    // ---- Ports ----
    public static List<OpenPortDto> Ports()
    {
        var found = new List<(string Protocol, IPAddress Address, int Port, string Inode)>();
        foreach (var (file, protocol) in new[] { ("tcp", "TCP"), ("tcp6", "TCP"), ("udp", "UDP"), ("udp6", "UDP") }) found.AddRange(ParseSockets(Read("/proc/net/" + file), protocol));
        var owners = Owners(found.Select(f => f.Inode).ToHashSet(StringComparer.Ordinal));
        return found.Select(f => SystemInventory.Port(f.Protocol, f.Address, f.Port, owners.GetValueOrDefault(f.Inode))).ToList();
    }

    internal static IEnumerable<(string Protocol, IPAddress Address, int Port, string Inode)> ParseSockets(string text, string protocol)
    {
        foreach (var p in text.Split('\n').Skip(1).Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length >= 10))
        {
            // 0A = lauscht. Bei UDP: 07 = nicht mit einer Gegenstelle verbunden.
            if (p[3] != (protocol == "TCP" ? "0A" : "07") || p[1].Split(':') is not [var address, var port]) continue;
            var bytes = Convert.FromHexString(address);
            for (var i = 0; i + 4 <= bytes.Length; i += 4) Array.Reverse(bytes, i, 4);
            yield return (protocol, new IPAddress(bytes), int.Parse(port, NumberStyles.HexNumber, CultureInfo.InvariantCulture), p[9]);
        }
    }

    private static Dictionary<string, string> Owners(HashSet<string> inodes)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var process in Directory.EnumerateDirectories("/proc").Where(d => char.IsAsciiDigit(Path.GetFileName(d)[0])))
        {
            if (result.Count == inodes.Count) break;
            try
            {
                foreach (var fd in Directory.EnumerateFiles(process + "/fd"))
                    if (new FileInfo(fd).LinkTarget is { } link && link.StartsWith("socket:[", StringComparison.Ordinal) && inodes.Contains(link[8..^1])) result.TryAdd(link[8..^1], Read(process + "/comm"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return result;
    }

    // ---- Freigaben ----
    public static List<ShareDto> Shares() => [.. ParseSamba(Read("/etc/samba/smb.conf")), .. ParseExports(Read("/etc/exports"))];

    internal static List<ShareDto> ParseSamba(string text)
    {
        var list = new List<ShareDto>();
        string? name = null, path = null, comment = null;
        var hidden = false;
        void Done() { if (name is not null && name.ToLowerInvariant() is not ("global" or "homes" or "printers" or "print$") && path is not null) list.Add(new(name, path, "SMB", comment, hidden || name.EndsWith('$'))); (path, comment, hidden) = (null, null, false); }
        foreach (var line in text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] is not ('#' or ';')))
        {
            if (line[0] == '[' && line[^1] == ']') { Done(); name = line[1..^1].Trim(); continue; }
            if (line.Split('=', 2, StringSplitOptions.TrimEntries) is not [var key, var value]) continue;
            switch (key.Replace(" ", "").ToLowerInvariant())
            {
                case "path": path = value; break;
                case "comment": comment = value.Length > 0 ? value : null; break;
                case "browseable" or "browsable": hidden = value.ToLowerInvariant() is "no" or "false" or "0"; break;
            }
        }
        Done();
        return list;
    }

    internal static List<ShareDto> ParseExports(string text)
        => text.Replace("\\\n", " ").Split('\n').Select(l => l.Split('#')[0].Trim()).Where(l => l.StartsWith('/') || l.StartsWith('"'))
            .Select(l => { var end = l[0] == '"' ? l.IndexOf('"', 1) : l.IndexOfAny([' ', '\t']); var path = (end < 0 ? l : l[..end]).Trim('"'); return new ShareDto(path, path, "NFS", end < 0 ? null : l[(end + 1)..].Trim(), false); }).ToList();

    // ---- Zertifikate ----
    private static readonly string[] CertFolders = ["/etc/letsencrypt/live", "/etc/pve/local", "/etc/nginx", "/etc/apache2", "/etc/httpd", "/etc/pki/tls/certs", "/etc/haproxy", "/etc/caddy", "/var/lib/caddy/.local/share/caddy/certificates", "/etc/ssl/private", "/etc/ssl/local", "/etc/postfix", "/etc/dovecot", "/etc/cockpit/ws-certs.d", "/opt/certs"];

    public static List<CertificateDto> Certificates()
    {
        var list = new List<CertificateDto>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 5, IgnoreInaccessible = true, AttributesToSkip = 0 };
        foreach (var file in CertFolders.Where(Directory.Exists).SelectMany(d => Directory.EnumerateFiles(d, "*", options).Take(2000)))
        {
            if (Path.GetExtension(file).ToLowerInvariant() is not (".pem" or ".crt" or ".cer" or ".cert") || Path.GetFileName(file) is "chain.pem" or "fullchain.pem" or "ca-bundle.crt" or "ca-bundle.trust.crt" or "pve-root-ca.pem") continue;
            var text = Read(file);
            if (text.Length > 200_000) continue;
            // Das erste ist das eigene, danach folgen die der Aussteller.
            foreach (var cert in SystemInventory.ParsePem(text, 1)) using (cert) list.Add(SystemInventory.Certificate(cert, file, null));
            if (list.Count >= 300) break;
        }
        return list;
    }

    // ---- Protokoll ----
    public static List<SystemEventDto>? Events()
        => File.Exists("/usr/bin/journalctl") ? ParseJournal(SystemTool.Run("/usr/bin/journalctl", "-p", "warning", "--since", $"-{SystemInventory.EventDays}d", "-n", SystemInventory.EventLimit.ToString(CultureInfo.InvariantCulture), "-o", "json", "--no-pager", "-q",
            "--output-fields=MESSAGE,PRIORITY,SYSLOG_IDENTIFIER,_SYSTEMD_UNIT")) : null;

    internal static List<SystemEventDto> ParseJournal(string text)
    {
        var list = new List<SystemEventDto>();
        foreach (var line in text.Split('\n').Where(l => l.StartsWith('{')))
            try
            {
                using var doc = JsonDocument.Parse(line);
                string? Text(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                if (Text("MESSAGE") is not { Length: > 0 } message || !long.TryParse(Text("__REALTIME_TIMESTAMP"), out var micro)) continue;
                var source = Text("SYSLOG_IDENTIFIER") ?? Text("_SYSTEMD_UNIT") ?? "System";
                list.Add(new(DateTimeOffset.FromUnixTimeSeconds(micro / 1_000_000), Text("PRIORITY") switch { "0" or "1" or "2" => "critical", "3" => "error", _ => "warning" }, source == "kernel" ? "Kernel" : "Journal", source, null, message, 1));
            }
            catch (JsonException) { }
        return list;
    }
}
