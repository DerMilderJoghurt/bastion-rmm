using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Infrastructure;

/// <summary>Einzelheiten zu einer Zeile im Inventar (ab 0.71.0), so viel das Gerät gemeldet hat. Leere Angaben fehlen.</summary>
public static class InfraDetails
{
    /// <param name="Mono">Kennungen, Adressen und Pfade in Schreibmaschinenschrift.</param>
    public sealed record Fact(string Name, string Value, bool Mono = false);
    public sealed record Block(string Title, IReadOnlyList<Fact> Facts);

    /// <param name="key">Programm, Dienst oder Rolle, sonst leer.</param>
    /// <param name="sub">Hersteller des Programms, null = egal welcher.</param>
    /// <param name="text">Version des Programms, ein Gerät kann mehrere haben. null = alle.</param>
    public static IReadOnlyList<Block> Of(string section, AgentEntity a, string? key, string? sub, string? text) => [.. (section switch
    {
        "software" => Software(a, key, sub, text),
        "services" => Services(a, key),
        "roles" => Roles(a, key),
        "hardware" => Hardware(a),
        "network" => Network(a),
        _ => [],
    }).Where(b => b.Facts.Count > 0)];

    /// <summary>Ein Block aus Name und Wert, Kennungen beginnen mit „#“.</summary>
    private static Block Make(string title, params (string Name, string? Value)[] facts)
        => new(title, [.. facts.Where(f => !string.IsNullOrWhiteSpace(f.Value)).Select(f => new Fact(f.Name.TrimStart('#'), f.Value!.Trim(), f.Name[0] == '#'))]);

    private static bool Same(string? a, string? b) => string.Equals(a?.Trim() ?? "", b?.Trim() ?? "", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<Block> Software(AgentEntity a, string? key, string? sub, string? text)
    {
        var found = (Json<List<SoftwareDto>>(a.SoftwareJson) ?? []).Where(s => Same(s.Name, key) && (sub is null || Same(s.Publisher, sub)) && (text is null || Same(s.Version, text))).Take(20).ToList();
        return found.Select((s, i) => Make(found.Count > 1 ? $"Eintrag {i + 1}" : "",
            ("Name", s.Name), ("Version", s.Version), ("Version der Programmdatei", s.FileVersion), ("Publisher", s.Publisher), ("Installiert am", s.Installed?.ToString("dd.MM.yyyy")), ("Größe", Bytes(s.SizeBytes)),
            ("Quelle", SourceName(s.Source)), ("Installiert für", s.Scope == "user" ? s.User is { Length: > 0 } u ? $"Benutzer {u}" : "Einen Benutzer" : "Alle Benutzer"),
            ("Beschreibung", s.Detail), ("#Ordner", s.Location), ("#Programmdatei", s.File), ("Quellpaket", s.FromSource is null or "-" ? null : $"{s.FromSource} {s.SourceVersion}"), ("#Kennung", s.Id)));
    }

    internal static string SourceName(string source) => source switch
    {
        "msi" => "MSI", "msi32" => "MSI (32 Bit)", "exe" => "Setup", "exe32" => "Setup (32 Bit)", "dpkg" => "APT", "rpm" => "RPM", "flatpak" => "Flatpak", "snap" => "Snap", "app" => "App",
        "brew" => "Homebrew (Terminal)", "cask" => "Homebrew (App)", _ => source,
    };

    internal static string StatusName(string status) => status switch
    {
        "running" => "Läuft", "stopped" => "Gestoppt", "starting" => "Startet", "stopping" => "Wird gestoppt", "paused" => "Angehalten", "failed" => "Fehlgeschlagen", _ => status,
    };

    internal static string StartName(string type) => type switch
    {
        "auto" => "Automatisch", "delayed" => "Automatisch (verzögert)", "manual" => "Manuell", "disabled" => "Deaktiviert", "boot" => "Boot", "system" => "System", _ => type,
    };

    private static IEnumerable<Block> Services(AgentEntity a, string? key)
    {
        // Dienste je Anmeldung heißen „Name_1a2b3“ und stehen in der Liste ohne die Endung.
        var found = (Json<List<ServiceDto>>(a.ServicesJson) ?? []).Where(s => Same(s.Name, key) || key is not null && s.Name.StartsWith(key + "_", StringComparison.OrdinalIgnoreCase)
            && s.Name.Length - key.Length is >= 5 and <= 9 && s.Name[(key.Length + 1)..].All(char.IsAsciiHexDigit)).Take(20).ToList();
        return found.Select((s, i) => Make(found.Count > 1 ? $"Eintrag {i + 1}" : "", ("Anzeigename", s.DisplayName), ("#Dienstname", s.Name),
            ("Status", StatusName(s.Status)),
            ("Starttyp", StartName(s.StartType)),
            ("Prozess-ID", s.Pid > 0 ? s.Pid.ToString() : null), ("Beschreibung", s.Description)));
    }

    private static IEnumerable<Block> Roles(AgentEntity a, string? key)
    {
        var all = Json<List<RoleDto>>(a.RolesJson) ?? [];
        string? Name(string? id) => all.FirstOrDefault(r => Same(r.Name, id))?.DisplayName ?? id;
        return all.Where(r => Same(r.Name, key)).Take(1).Select(r => Make("", ("Name", r.DisplayName), ("#Technischer Name", r.Name),
            ("Art", r.Type switch { "role" => "Rolle", "roleservice" => "Rollendienst", "feature" => "Feature", _ => r.Type }), ("Gehört zu", Name(r.Parent)),
            ("Dazu installiert", string.Join(", ", all.Where(x => Same(x.Parent, r.Name)).Select(x => x.DisplayName).Order(StringComparer.CurrentCultureIgnoreCase)))));
    }

    private static IEnumerable<Block> Hardware(AgentEntity a)
    {
        var h = Json<HardwareDto>(a.HardwareJson);
        var o = DeviceOverview.From(a, h, []);
        var os = OsParts.Of(a);
        var fw = h?.Firmware;
        yield return Make("Gerät", ("Hersteller", a.Manufacturer), ("Modell", a.Model), ("#Seriennummer", a.SerialNumber), ("Bauform", o.SystemType), ("Art", o.Virtualization), ("Geräteklasse", o.Type));
        yield return Make("Betriebssystem", ("Name", os.Name), ("Funktionsupdate", os.Feature), ("Build", os.Build));
        yield return Make("Prozessor", ("Modell", o.Cpu), ("Kerne", o.PhysicalCores?.ToString()), ("Threads", o.LogicalCores?.ToString()), ("Sockel", o.Sockets?.ToString()), ("Architektur", fw?.Architecture));
        yield return Make("Arbeitsspeicher", [("Gesamt", Bytes(a.TotalMemoryBytes)), .. (h?.Memory ?? []).Take(64).Select(m => (m.Slot is { Length: > 0 } s ? s : "Riegel",
            (string?)Line(Bytes(m.CapacityBytes), m.Type, m.SpeedMhz is > 0 ? $"{m.SpeedMhz} MHz" : null, m.Manufacturer, m.PartNumber)))]);
        yield return Make("Laufwerke", [.. (Json<List<DriveDto>>(a.DrivesJson, JsonSerializerOptions.Default) ?? []).Take(64).Select(d => (d.Name,
            (string?)Line(Bytes(d.TotalBytes), $"{Bytes(d.FreeBytes) ?? "0 GB"} frei", d.Label, d.Format, d.Kind, d.Ssd ? "SSD" : null)))]);
        yield return Make("Grafikkarten", [.. (h?.Gpus ?? []).Take(16).Select((g, i) => (h!.Gpus!.Count > 1 ? $"Karte {i + 1}" : "Karte", (string?)Line(DeviceOverview.GpuName(g.Name), Bytes(g.MemoryBytes), g.Driver is { Length: > 0 } d ? $"Treiber {d}" : null)))]);
        yield return Make("Bildschirme", [.. (h?.Monitors ?? []).Take(16).Select(m => (m.Name is { Length: > 0 } n ? n : "Bildschirm", (string?)Line(m.Width > 0 && m.Height > 0 ? $"{m.Width} × {m.Height}" : "Angeschlossen", m.RefreshHz is > 0 ? $"{m.RefreshHz} Hz" : null,
            m.DiagonalInch is { } inch ? $"{inch:0.#} Zoll".Replace('.', ',') : null, m.Connection, m.Manufacturer, m.Serial is { Length: > 0 } s ? $"Seriennummer {s}" : null)))]);
        yield return Make("Mainboard und BIOS", ("Mainboard", Line(fw?.BoardVendor, fw?.BoardModel)), ("#Seriennummer des Mainboards", fw?.BoardSerial), ("BIOS", Line(fw?.BiosVendor, fw?.BiosVersion)), ("BIOS vom", fw?.BiosDate));
    }

    private static IEnumerable<Block> Network(AgentEntity a)
    {
        var h = Json<HardwareDto>(a.HardwareJson);
        var o = DeviceOverview.From(a, h, Json<List<NetworkAdapterDto>>(a.NetworkJson, JsonSerializerOptions.Default) ?? []);
        yield return Make("Gerät", ("#Öffentliche IP", o.PublicIp), ("Domäne", o.Domain), ("#DNS-Name", o.DnsName));
        var cards = (h?.Adapters ?? []).Where(n => n.Type != "loopback").OrderByDescending(n => n.Primary).ThenByDescending(n => n.Up).Take(32).ToList();
        foreach (var n in cards)
            yield return Make(n.Primary ? $"{n.Name} (Verbindung ins Netz)" : n.Name, ("Zustand", n.Up ? "Verbunden" : "Getrennt"), ("Karte", n.Description),
                ("Art", n.Type switch { "ethernet" => "Kabel", "wireless" => "WLAN", "tunnel" => "Tunnel", _ => null }), ("#Adressen", string.Join("\n", n.Addresses.Select((ip, i) => n.Prefixes is { } p && p.Count == n.Addresses.Count ? $"{ip}/{p[i]}" : ip))),
                ("#MAC-Adresse", n.Mac), ("#Gateway", string.Join("\n", n.Gateways)), ("#DNS-Server", string.Join("\n", n.Dns)), ("Adresse über DHCP", n.Dhcp switch { true => "Ja", false => "Nein, fest eingetragen", _ => null }),
                ("Geschwindigkeit", n.Up && n.SpeedBps > 0 ? n.SpeedBps >= 1_000_000_000 ? $"{n.SpeedBps / 1e9:0.#} Gbit/s".Replace('.', ',') : $"{n.SpeedBps / 1e6:0} Mbit/s" : null));
        // Ältere Agents melden nur Name, MAC und IPv4.
        if (cards.Count == 0)
            foreach (var n in (Json<List<NetworkAdapterDto>>(a.NetworkJson, JsonSerializerOptions.Default) ?? []).Take(32))
                yield return Make(n.Name, ("Zustand", n.Up ? "Verbunden" : "Getrennt"), ("#Adressen", string.Join("\n", n.IPv4)), ("#MAC-Adresse", n.Mac));
    }

    private static string? Line(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim())) is { Length: > 0 } line ? line : null;

    internal static string? Bytes(long? n) => n is not > 0 ? null : (n >= 1L << 40 ? $"{n.Value / (double)(1L << 40):0.##} TB" : n >= 1L << 30 ? $"{n.Value / (double)(1L << 30):0.#} GB" : $"{Math.Max(0.1, n.Value / (double)(1L << 20)):0.#} MB").Replace('.', ',');

    private static T? Json<T>(string? json, JsonSerializerOptions? options = null) where T : class
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<T>(json, options ?? JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }
}
