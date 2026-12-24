using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Bastion.Agent.Platform.Inventory;

internal static partial class Areas
{
    // ---- Defender-Ausnahmen ----
    [SupportedOSPlatform("windows")]
    private static List<AreaRow> DefenderExclusions()
    {
        var rows = new List<AreaRow>();
        foreach (var (root, origin) in new[] { (@"SOFTWARE\Policies\Microsoft\Windows Defender\Exclusions", "Gruppenrichtlinie"), (@"SOFTWARE\Microsoft\Windows Defender\Exclusions", "Dieses Gerät") })
            foreach (var kind in new[] { "Paths", "Extensions", "Processes", "IpAddresses" })
                using (var key = Registry.LocalMachine.OpenSubKey($@"{root}\{kind}"))
                    foreach (var name in key?.GetValueNames() ?? []) if (name.Length > 0) rows.Add(Exclusion(name, kind, origin));
        // Intune trägt alles in eine Zeile ein.
        using (var intune = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows Defender\Policy Manager"))
            foreach (var (value, kind) in new[] { ("ExcludedPaths", "Paths"), ("ExcludedExtensions", "Extensions"), ("ExcludedProcesses", "Processes") })
                foreach (var name in (intune?.Text(value) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) rows.Add(Exclusion(name.TrimEnd('=', '0'), kind, "Intune"));
        return rows.OrderBy(r => r.Text("tone") == "bad" ? 0 : r.Text("tone") == "warn" ? 1 : 2).ThenBy(r => r.Text("title"), StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static AreaRow Exclusion(string name, string kind, string origin)
    {
        var (state, tone) = Rate(name, kind);
        return new(("title", name), ("kind", kind switch { "Paths" => "Ordner oder Datei", "Extensions" => "Dateiendung", "Processes" => "Programm", _ => "IP-Adresse" }), ("state", state), ("tone", tone), ("origin", origin));
    }

    /// <summary>Worüber Schadsoftware gern kommt.</summary>
    internal static (string Text, string? Tone) Rate(string name, string kind)
    {
        var n = name.Trim().Trim('"').TrimEnd('\\', '*').ToLowerInvariant();
        var last = n[(n.LastIndexOf('\\') + 1)..];
        if (kind == "Extensions") return n.TrimStart('.') is "exe" or "dll" or "ps1" or "bat" or "cmd" or "vbs" or "js" or "msi" or "scr" or "com" or "hta" ? ("Riskant: Programme und Skripte", "bad") : ("Unauffällig", null);
        if (kind == "Paths" && (n.Length == 0 || Regex.IsMatch(n, "^[a-z]:$"))) return ("Riskant: ganzes Laufwerk", "bad");
        if (kind == "Paths" && Regex.IsMatch(n, @"^([a-z]:|%systemdrive%)\\(windows|users|programdata|program files( \(x86\))?|windows\\(temp|system32))$|^%(temp|tmp|windir|systemroot|userprofile|appdata|localappdata|public|programdata)%$")) return ("Riskant: sehr großer Bereich", "bad");
        if (kind == "Paths" && Regex.IsMatch(n, @"\\(temp|tmp|downloads)$|\\appdata\\(local|roaming)$")) return ("Prüfen: Benutzer können dort schreiben", "warn");
        if (kind == "Processes" && last is "powershell.exe" or "pwsh.exe" or "cmd.exe" or "wscript.exe" or "cscript.exe" or "mshta.exe" or "rundll32.exe" or "regsvr32.exe" or "explorer.exe" or "svchost.exe") return ("Riskant: startet beliebige Befehle", "bad");
        if (kind == "Processes" && !n.Contains('\\')) return ("Prüfen: gilt für jeden Ordner", "warn");
        return ("Unauffällig", null);
    }

    // ---- SSH-Schlüssel ----
    private static List<AreaRow>? SshKeys()
    {
        var rows = new List<AreaRow>();
        var files = new List<(string Account, string File)>();
        foreach (var p in People()) foreach (var name in new[] { "authorized_keys", "authorized_keys2" }) files.Add((p.Name, Path.Combine(p.Home, ".ssh", name)));
        var server = OperatingSystem.IsWindows() ? @"C:\ProgramData\ssh" : "/etc/ssh";
        if (OperatingSystem.IsWindows()) files.Add(("Alle Administratoren", Path.Combine(server, "administrators_authorized_keys")));
        foreach (var (account, file) in files) foreach (var line in Read(file).Split('\n')) if (SshKey(line, account, file) is { } row) rows.Add(row);
        // Ohne SSH-Server gibt es den Bereich nicht, außer jemand hat Schlüssel hinterlegt.
        return rows.Count > 0 || File.Exists(Path.Combine(server, "sshd_config")) ? rows : null;
    }

    [GeneratedRegex(@"(?:^|\s)((?:sk-)?(?:ssh|ecdsa)-[A-Za-z0-9@.\-]+)\s+(AAAA[A-Za-z0-9+/=]+)(?:\s+(.*))?$")] private static partial Regex SshLine();

    internal static AreaRow? SshKey(string line, string account, string file)
    {
        line = line.Trim();
        if (line.Length == 0 || line[0] == '#' || SshLine().Match(line) is not { Success: true } m) return null;
        byte[] blob;
        try { blob = Convert.FromBase64String(m.Groups[2].Value); } catch (FormatException) { return null; }
        var type = m.Groups[1].Value;
        var bits = type == "ssh-rsa" ? RsaBits(blob) : 0;
        var limits = line[..m.Groups[1].Index].Trim();
        var (state, tone) = type == "ssh-dss" ? ("Unsicher: DSA", "bad") : bits is > 0 and < 2048 ? ($"Unsicher: nur {bits} Bit", "bad") : account == "root" && limits.Length == 0 ? ("Voller Zugriff als root", "warn") : ("In Ordnung", "ok");
        return new(("title", m.Groups[3].Value is { Length: > 0 } name ? name : "Ohne Namen"), ("account", account), ("kind", type switch { "ssh-rsa" => $"RSA {bits}", "ssh-ed25519" => "Ed25519", "ssh-dss" => "DSA", _ when type.StartsWith("sk-", StringComparison.Ordinal) => "Sicherheitsschlüssel", _ => "ECDSA" }),
            ("state", state), ("tone", tone), ("finger", "SHA256:" + Convert.ToBase64String(SHA256.HashData(blob)).TrimEnd('=')), ("limits", limits), ("path", file));
    }

    /// <summary>Aufbau: dreimal Länge (4 Byte) und Wert, der dritte ist der Modul.</summary>
    private static int RsaBits(byte[] blob)
    {
        var at = 0;
        for (var i = 0; i < 3; i++)
        {
            if (at + 4 > blob.Length) return 0;
            var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(blob.AsSpan(at));
            at += 4;
            if (length < 0 || at + length > blob.Length) return 0;
            if (i == 2) { while (length > 0 && blob[at] == 0) { at++; length--; } return length == 0 ? 0 : length * 8 - System.Numerics.BitOperations.LeadingZeroCount(blob[at]) + 24; }
            at += length;
        }
        return 0;
    }

    // ---- Mac ----
    private static List<AreaRow> MacSecurity()
    {
        var rows = new List<AreaRow>();
        void Add(string title, string state, string? tone, string? note = null) => rows.Add(new(("title", title), ("state", state), ("tone", tone), ("note", note)));
        var vault = SystemTool.Run("/usr/bin/fdesetup", "status");
        if (vault.Length > 0) Add("FileVault", vault.Contains("is On", StringComparison.Ordinal) ? "An" : "Aus", vault.Contains("is On", StringComparison.Ordinal) ? "ok" : "bad", vault.Contains("progress", StringComparison.OrdinalIgnoreCase) ? "Ver- oder Entschlüsselung läuft." : null);
        var gate = SystemTool.Run("/usr/sbin/spctl", "--status");
        if (gate.Length > 0) Add("Gatekeeper", gate.Contains("enabled", StringComparison.Ordinal) ? "An" : "Aus", gate.Contains("enabled", StringComparison.Ordinal) ? "ok" : "bad");
        var sip = SystemTool.Run("/usr/bin/csrutil", "status");
        if (sip.Length > 0) Add("Systemschutz (SIP)", sip.Contains("enabled", StringComparison.Ordinal) ? "An" : sip.Contains("disabled", StringComparison.Ordinal) ? "Aus" : "Angepasst", sip.Contains("enabled", StringComparison.Ordinal) ? "ok" : "bad");
        var wall = SystemTool.Run("/usr/libexec/ApplicationFirewall/socketfilterfw", "--getglobalstate");
        if (wall.Length > 0) Add("Firewall", wall.Contains("enabled", StringComparison.Ordinal) ? "An" : "Aus", wall.Contains("enabled", StringComparison.Ordinal) ? "ok" : "warn");
        rows.Add(TimeMachine(SystemTool.Run("/usr/bin/tmutil", "destinationinfo"), SystemTool.Run("/usr/bin/plutil", "-convert", "xml1", "-o", "-", "/Library/Preferences/com.apple.TimeMachine.plist"), DateTimeOffset.UtcNow));
        return rows;
    }

    internal static AreaRow TimeMachine(string destinations, string plist, DateTimeOffset now)
    {
        var names = string.Join(", ", Regex.Matches(destinations, @"^Name\s*:\s*(.+)$", RegexOptions.Multiline).Select(m => m.Groups[1].Value.Trim()));
        if (names.Length == 0) return new(("title", "Time Machine"), ("state", "Nicht eingerichtet"), ("tone", "warn"));
        // Alle Zeitpunkte unter SnapshotDates, sonst nur den letzten bekannten.
        var part = Regex.Match(plist, "<key>SnapshotDates</key>\\s*<array>(.*?)</array>", RegexOptions.Singleline) is { Success: true } m ? m.Groups[1].Value : "";
        var last = Regex.Matches(part, "<date>([^<]+)</date>").Select(d => DateTimeOffset.TryParse(d.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : default).DefaultIfEmpty().Max();
        if (last == default) return new(("title", "Time Machine"), ("state", "Noch keine Sicherung"), ("tone", "bad"), ("note", $"Ziel: {names}"));
        var days = (now - last).TotalDays;
        return new(("title", "Time Machine"), ("state", days < 1 ? "Heute gesichert" : $"Vor {Days(days)} gesichert".Replace("Tage ", "Tagen ", StringComparison.Ordinal)), ("tone", days < 3 ? "ok" : days < 14 ? "warn" : "bad"), ("note", $"Letzte Sicherung {last.ToLocalTime():dd.MM.yyyy, HH:mm}, Ziel: {names}"));
    }

    private static List<AreaRow> MacProfiles()
    {
        var rows = ParseProfiles(SystemTool.Run("/usr/bin/profiles", "-C", "-v"));
        var mdm = SystemTool.Run("/usr/bin/profiles", "status", "-type", "enrollment");
        var on = Regex.IsMatch(mdm, @"MDM enrollment:\s*Yes", RegexOptions.IgnoreCase);
        if (mdm.Length > 0) rows.Insert(0, new(("title", "Verwaltung (MDM)"), ("state", on ? "Verwaltet" : "Nicht verwaltet"), ("tone", on ? "info" : null), ("maker", Regex.Match(mdm, @"MDM server:\s*https?://([^/\s]+)", RegexOptions.IgnoreCase).Groups[1].Value), ("account", "Dieser Mac"),
            ("content", Regex.IsMatch(mdm, @"Enrolled via DEP:\s*Yes", RegexOptions.IgnoreCase) ? "Automatische Geräteregistrierung" : null)));
        return rows;
    }

    /// <summary>„_computerlevel[1] attribute: name: WLAN Büro“ und „_computerlevel[1] payload[1] type = com.apple.wifi.managed“.</summary>
    internal static List<AreaRow> ParseProfiles(string text)
    {
        var all = new List<(string Key, Dictionary<string, string> Facts, List<string> Parts)>();
        foreach (Match m in Regex.Matches(text, @"^\s*(\S+)\[(\d+)\] (?:attribute: (\w+): (.*)|payload\[\d+\] type\s*=\s*(\S+))$", RegexOptions.Multiline))
        {
            var key = $"{m.Groups[1].Value}[{m.Groups[2].Value}]";
            var i = all.FindIndex(x => x.Key == key);
            if (i < 0) { all.Add((key, [], [])); i = all.Count - 1; }
            if (m.Groups[3].Success) all[i].Facts[m.Groups[3].Value] = m.Groups[4].Value.Trim(); else all[i].Parts.Add(m.Groups[5].Value);
        }
        return all.Select(p => new AreaRow(("title", p.Facts.GetValueOrDefault("name") ?? p.Facts.GetValueOrDefault("profileIdentifier")), ("maker", p.Facts.GetValueOrDefault("organization")), ("account", p.Key.StartsWith("_computerlevel", StringComparison.Ordinal) ? "Dieser Mac" : p.Key.Split('[')[0]),
            ("installed", DateTimeOffset.TryParse(p.Facts.GetValueOrDefault("installationDate"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null), ("state", p.Facts.GetValueOrDefault("removalDisallowed")?.ToUpperInvariant() is "TRUE" or "YES" ? "Nein" : "Ja"),
            ("content", string.Join('\n', p.Parts)), ("ident", p.Facts.GetValueOrDefault("profileIdentifier")))).ToList();
    }
}
