using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Bastion.Agent.Platform.Inventory;

internal static partial class Areas
{
    // ---- Angeschlossene Geräte ----
    [SupportedOSPlatform("windows")]
    private static List<AreaRow> AttachedWindows()
    {
        var rows = WindowsSystem.Query(WindowsSystem.Cim, "SELECT Name, PNPClass, Manufacturer, ConfigManagerErrorCode, DeviceID, Service FROM Win32_PnPEntity", o =>
        {
            var (id, name, service) = (WindowsSystem.Text(o, "DeviceID") ?? "", WindowsSystem.Text(o, "Name"), WindowsSystem.Text(o, "Service") ?? "");
            var (type, error) = (WindowsSystem.Text(o, "PNPClass"), (int)WindowsSystem.Number(o, "ConfigManagerErrorCode"));
            // 45 = gerade nicht angeschlossen.
            if (error == 45) return null;
            var bad = error is not (0 or 22);
            if (!bad && !IsAttached(id, type, service)) return null;
            return new AreaRow(("title", name ?? id), ("kind", DeviceKind(type)), ("state", error == 0 ? "In Ordnung" : error == 22 ? "Deaktiviert" : DeviceError(error)), ("tone", error == 0 ? "ok" : error == 22 ? "warn" : "bad"),
                ("maker", WindowsSystem.Text(o, "Manufacturer") is { } maker && maker[0] != '(' ? maker : null), ("driver", service), ("ident", id));
        });
        return rows.DistinctBy(r => (r.Text("title"), r.Text("ident"))).OrderBy(r => r.Text("tone") == "bad" ? 0 : 1).ThenBy(r => r.Text("kind"), StringComparer.Ordinal).ThenBy(r => r.Text("title"), StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Nur, was jemand ansteckt oder koppelt. Hubs, zusammengesetzte Geräte und Teile eines Geräts zählen nicht.</summary>
    internal static bool IsAttached(string id, string? type, string service)
    {
        if (type is "Camera" or "Image" or "Monitor" or "SmartCardReader" or "Biometric") return true;
        if (id.StartsWith(@"BTHENUM\DEV_", StringComparison.OrdinalIgnoreCase) || id.StartsWith(@"BTHLE\DEV_", StringComparison.OrdinalIgnoreCase)) return true;
        if (id.StartsWith(@"USBSTOR\", StringComparison.OrdinalIgnoreCase) || id.StartsWith(@"UASPSTOR\", StringComparison.OrdinalIgnoreCase)) return true;
        return id.StartsWith(@"USB\VID", StringComparison.OrdinalIgnoreCase) && !service.StartsWith("usbhub", StringComparison.OrdinalIgnoreCase) && service.ToLowerInvariant() is not ("usbccgp" or "usbstor" or "uaspstor");
    }

    private static string DeviceKind(string? type) => type switch
    {
        "Camera" or "Image" => "Kamera", "Monitor" => "Bildschirm", "Bluetooth" => "Bluetooth", "DiskDrive" or "WPD" or "SCSIAdapter" => "Speicher", "Keyboard" => "Tastatur", "Mouse" => "Maus", "HIDClass" => "Eingabegerät", "Net" => "Netzwerk", "MEDIA" or "AudioEndpoint" => "Audio",
        "Printer" or "PrintQueue" => "Drucker", "SmartCardReader" => "Kartenleser", "Biometric" => "Fingerabdruck, Gesicht", "Ports" => "Serieller Anschluss", "Display" => "Grafik", "USB" => "USB", "Modem" => "Modem", "System" => "System", "Processor" => "Prozessor", null => "Unbekannt", _ => type,
    };

    /// <summary>Nummern aus dem Geräte-Manager.</summary>
    internal static string DeviceError(int code) => $"Fehler {code}" + code switch
    {
        1 => ": falsch eingerichtet", 3 => ": Treiber beschädigt oder zu wenig Speicher", 10 => ": startet nicht", 12 => ": zu wenig freie Ressourcen", 14 => ": Neustart nötig", 18 => ": Treiber neu installieren", 19 => ": Eintrag in der Registrierung beschädigt", 21 => ": wird entfernt", 24 => ": nicht richtig angeschlossen oder ohne Treiber", 28 => ": kein Treiber installiert",
        29 => ": im BIOS deaktiviert", 31 or 32 => ": Treiber lädt nicht", 37 => ": Treiber startet nicht", 38 => ": alter Treiber noch im Speicher", 39 => ": Treiber fehlt oder ist beschädigt", 43 => ": Gerät meldet ein Problem", 48 => ": Treiber gesperrt", 52 => ": Treiber ohne gültige Signatur", _ => "",
    };

    private static List<AreaRow>? AttachedLinux()
    {
        const string Usb = "/sys/bus/usb/devices";
        if (!Directory.Exists(Usb)) return null;
        var rows = new List<AreaRow>();
        foreach (var dir in Dirs(Usb).OrderBy(d => d, StringComparer.Ordinal))
        {
            string? Value(string name) => Read(Path.Combine(dir, name)).Trim() is { Length: > 0 } v ? v : null;
            // „1-2:1.0“ ist ein Teil von „1-2“, Klasse 09 sind Hubs.
            if (Path.GetFileName(dir).Contains(':') || Value("idVendor") is not { } vendor || Value("bDeviceClass") == "09") continue;
            var parts = Dirs(Usb, Path.GetFileName(dir) + ":*");
            var type = parts.Select(d => Read(Path.Combine(d, "bInterfaceClass")).Trim()).FirstOrDefault(c => c is { Length: 2 } and not "ff") ?? Value("bDeviceClass");
            var driver = parts.Select(d => { try { return Path.GetFileName(new DirectoryInfo(Path.Combine(d, "driver")).LinkTarget); } catch (IOException) { return null; } }).OfType<string>().Distinct().ToList();
            rows.Add(new(("title", Value("product") ?? $"USB-Gerät {vendor}:{Value("idProduct")}"), ("kind", type switch { "01" => "Audio", "03" => "Eingabegerät", "06" or "0e" => "Kamera", "07" => "Drucker", "08" => "Speicher", "0b" => "Kartenleser", "e0" => "Bluetooth, Funk", "02" or "0a" => "Netzwerk", _ => "USB" }),
                ("state", parts.Length > 0 && driver.Count == 0 ? "Kein Treiber" : "In Ordnung"), ("tone", parts.Length > 0 && driver.Count == 0 ? "warn" : "ok"), ("maker", Value("manufacturer")), ("driver", string.Join(", ", driver)), ("ident", $"{vendor}:{Value("idProduct")}")));
        }
        return rows;
    }

    private static List<AreaRow> AttachedMac()
    {
        var rows = new List<AreaRow>();
        var text = SystemTool.Run("/usr/sbin/system_profiler", "SPUSBDataType", "SPUSBHostDataType", "SPCameraDataType", "SPBluetoothDataType", "-json");
        return text.Length == 0 ? rows : ParseMacDevices(text);
    }

    internal static List<AreaRow> ParseMacDevices(string json)
    {
        var rows = new List<AreaRow>();
        using var doc = JsonDocument.Parse(json);
        foreach (var part in doc.RootElement.EnumerateObject())
        {
            if (part.Value.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in part.Value.EnumerateArray())
                if (part.Name == "SPBluetoothDataType") { if (At(item, "device_connected") is { ValueKind: JsonValueKind.Array } on) foreach (var d in on.EnumerateArray()) foreach (var x in d.EnumerateObject()) rows.Add(new(("title", x.Name), ("kind", "Bluetooth"), ("state", "Verbunden"), ("tone", "ok"), ("ident", Str(At(x.Value, "device_address"))))); }
                else if (part.Name == "SPCameraDataType") rows.Add(new(("title", Str(At(item, "_name"))), ("kind", "Kamera"), ("state", "In Ordnung"), ("tone", "ok"), ("ident", Str(At(item, "spcamera_unique-id")))));
                else Usb(item);
        }
        return rows.Where(r => r.Text("title").Length > 0).DistinctBy(r => (r.Text("title"), r.Text("ident"))).ToList();

        void Usb(JsonElement e)
        {
            var vendor = Str(At(e, "vendor_id")) ?? Str(At(e, "USBDeviceKeyVendorID"));
            var name = Str(At(e, "_name")) ?? "";
            if (vendor is not null && !name.Contains("Hub", StringComparison.OrdinalIgnoreCase))
                rows.Add(new(("title", name), ("kind", At(e, "Media") is not null ? "Speicher" : "USB"), ("state", "In Ordnung"), ("tone", "ok"), ("maker", Str(At(e, "manufacturer")) ?? Str(At(e, "USBDeviceKeyVendorName"))), ("ident", $"{vendor.Split(' ')[0]} {Str(At(e, "product_id")) ?? Str(At(e, "USBDeviceKeyProductID"))}".Trim())));
            if (At(e, "_items") is { ValueKind: JsonValueKind.Array } items) foreach (var i in items.EnumerateArray()) Usb(i);
        }
    }

    // ---- RAM ----
    internal sealed record Stick(string Slot, long Size, string? Kind, string? Speed, string? Maker, string? Part);

    [SupportedOSPlatform("windows")]
    private static List<AreaRow>? MemoryWindows()
    {
        var sticks = WindowsSystem.Query(WindowsSystem.Cim, "SELECT * FROM Win32_PhysicalMemory", o => new Stick(WindowsSystem.Text(o, "DeviceLocator") ?? WindowsSystem.Text(o, "BankLabel") ?? "Steckplatz", WindowsSystem.Number(o, "Capacity"),
            MemoryKind((int)WindowsSystem.Number(o, "SMBIOSMemoryType")), Math.Max(WindowsSystem.Number(o, "ConfiguredClockSpeed"), 0) is var mhz && mhz > 0 ? $"{mhz} MHz" : null, WindowsSystem.Text(o, "Manufacturer"), WindowsSystem.Text(o, "PartNumber")));
        var arrays = WindowsSystem.Query(WindowsSystem.Cim, "SELECT * FROM Win32_PhysicalMemoryArray", o => new Tuple<int, long>((int)WindowsSystem.Number(o, "MemoryDevices"), Math.Max(WindowsSystem.Number(o, "MaxCapacityEx"), WindowsSystem.Number(o, "MaxCapacity")) * 1024));
        return MemoryRows(sticks, arrays.Sum(a => a.Item1), arrays.Sum(a => a.Item2), null);
    }

    private static string? MemoryKind(int type) => type switch { 20 => "DDR", 21 or 22 => "DDR2", 24 => "DDR3", 26 => "DDR4", 27 => "LPDDR", 28 => "LPDDR2", 29 => "LPDDR3", 30 => "LPDDR4", 34 => "DDR5", 35 => "LPDDR5", _ => null };

    /// <param name="names">Namen aller Steckplätze, soweit bekannt.</param>
    internal static List<AreaRow>? MemoryRows(List<Stick> sticks, int slots, long max, List<string>? names)
    {
        if (sticks.Count == 0 && slots == 0) return null;
        // Manche Mainboards melden weniger Plätze, als belegt sind.
        slots = Math.Max(slots, sticks.Count);
        var (sum, free) = (sticks.Sum(s => s.Size), slots - sticks.Count);
        var rows = new List<AreaRow> { new(("title", "Insgesamt"), ("state", free > 0 ? $"{free} von {slots} frei" : "Alle belegt"), ("tone", free > 0 ? "info" : null), ("size", sum), ("max", max >= sum && max > 0 ? max : null)) };
        // Fest verlöteter Speicher steht auch als Steckplatz da.
        rows.AddRange(sticks.OrderBy(s => s.Slot, StringComparer.OrdinalIgnoreCase).Select(s => new AreaRow(("title", s.Slot), ("state", "Belegt"), ("tone", "ok"), ("size", s.Size), ("kind", s.Kind), ("speed", s.Speed), ("maker", s.Maker is "Unknown" or "Undefined" ? null : s.Maker), ("part", s.Part))));
        var open = names?.Where(n => sticks.All(s => s.Slot != n)).ToList();
        for (var i = 0; i < free; i++) rows.Add(new(("title", open?.ElementAtOrDefault(i) ?? $"Freier Steckplatz {i + 1}"), ("state", "Frei"), ("tone", "info")));
        return rows;
    }

    private static List<AreaRow>? MemoryLinux()
    {
        var tool = new[] { "/usr/sbin/dmidecode", "/sbin/dmidecode", "/usr/bin/dmidecode" }.FirstOrDefault(File.Exists);
        return tool is null ? null : ParseDmi(SystemTool.Run(tool, "-t", "16,17"));
    }

    internal static List<AreaRow>? ParseDmi(string text)
    {
        var (sticks, names, slots, max) = (new List<Stick>(), new List<string>(), 0, 0L);
        foreach (var block in Regex.Split(text, @"\n\s*\n"))
        {
            string? Value(string key) => Regex.Match(block, $@"^\s+{key}: (.+)$", RegexOptions.Multiline) is { Success: true } m && m.Groups[1].Value.Trim() is { Length: > 0 } v && v is not ("Unknown" or "Not Specified" or "None" or "NO DIMM") ? v : null;
            if (block.Contains("Physical Memory Array\n", StringComparison.Ordinal)) { slots += int.TryParse(Value("Number Of Devices"), out var n) ? n : 0; max += Bytes(Value("Maximum Capacity")); }
            else if (block.Contains("Memory Device\n", StringComparison.Ordinal))
            {
                var slot = Value("Locator") ?? $"Steckplatz {names.Count + 1}";
                names.Add(slot);
                if (Bytes(Value("Size")) is > 0 and var size) sticks.Add(new(slot, size, Value("Type"), (Value("Configured Memory Speed") ?? Value("Speed"))?.Replace("MT/s", "MHz", StringComparison.Ordinal), Value("Manufacturer"), Value("Part Number")));
            }
        }
        return MemoryRows(sticks, slots, max, names);

        static long Bytes(string? size) => size?.Split(' ') is [var n, var unit] && long.TryParse(n, out var v) ? v << unit switch { "TB" => 40, "GB" => 30, "MB" => 20, _ => 10 } : 0;
    }

    private static List<AreaRow>? MemoryMac()
    {
        if (SystemTool.Run("/usr/sbin/system_profiler", "SPMemoryDataType", "-json") is not { Length: > 0 } text) return null;
        using var doc = JsonDocument.Parse(text);
        if (At(doc.RootElement, "SPMemoryDataType") is not { ValueKind: JsonValueKind.Array } list) return null;
        var sticks = new List<Stick>();
        foreach (var part in list.EnumerateArray())
        {
            // Apple-Prozessoren: Der Speicher sitzt fest im Prozessor.
            if (At(part, "_items") is not { ValueKind: JsonValueKind.Array } items)
                return Size(Str(At(part, "SPMemoryDataType"))) is > 0 and var total ? [new(("title", "Insgesamt"), ("state", "Fest verbaut"), ("size", total), ("max", total), ("kind", Str(At(part, "dimm_type"))), ("maker", Str(At(part, "dimm_manufacturer"))))] : null;
            foreach (var i in items.EnumerateArray()) sticks.Add(new(Str(At(i, "_name")) ?? "Steckplatz", Size(Str(At(i, "dimm_size"))), Str(At(i, "dimm_type")), Str(At(i, "dimm_speed")), Str(At(i, "dimm_manufacturer")), Str(At(i, "dimm_part_number"))));
        }
        return MemoryRows(sticks.Where(s => s.Size > 0).ToList(), sticks.Count, 0, sticks.Select(s => s.Slot).ToList());

        static long Size(string? text) => text?.Split(' ') is [var n, "GB"] && long.TryParse(n, out var v) ? v << 30 : 0;
    }

    // ---- Mobilfunk ----
    [SupportedOSPlatform("windows")]
    private static List<AreaRow>? MobileWindows()
    {
        // Die Verwaltungsschnittstelle von Windows, sie braucht das Konto SYSTEM.
        var rows = WindowsSystem.TryQuery("Mobilfunk", @"\\.\root\cimv2\mdm\dmmap", "SELECT * FROM MDM_DeviceStatus_CellularIdentities01_01", o => WindowsSystem.Text(o, "InstanceID") is { Length: 15 } imei && imei.All(char.IsAsciiDigit)
            ? new AreaRow(("title", "Mobilfunkmodem"), ("imei", imei), ("sim", WindowsSystem.Text(o, "ICCID")), ("phone", WindowsSystem.Text(o, "PhoneNumber")), ("provider", WindowsSystem.Text(o, "CommercializationOperator"))) : null);
        var netsh = Path.Combine(Environment.SystemDirectory, "netsh.exe");
        var found = ParseMbn(SystemTool.Run(netsh, "mbn", "show", "interfaces"), SystemTool.Run(netsh, "mbn", "show", "readyinfo", "interface=*"));
        foreach (var f in found)
        {
            var row = rows.FirstOrDefault(r => r.Text("imei") == f.Text("imei"));
            if (row is null) rows.Add(f); else foreach (var (key, value) in f) if (key == "title" || !row.ContainsKey(key)) row[key] = value;
        }
        foreach (var r in rows) if (!r.ContainsKey("state")) r.Put("state", r.Text("sim").Length > 0 ? "SIM eingelegt" : "Keine SIM").Put("tone", r.Text("sim").Length > 0 ? "ok" : null);
        return rows.Count > 0 ? rows : HasService("WwanSvc") ? [] : null;
    }

    /// <summary>Die Ausgabe ist je nach Sprache von Windows anders beschriftet, deshalb zählen vor allem die Werte.</summary>
    internal static List<AreaRow> ParseMbn(string interfaces, string ready)
    {
        var rows = new List<AreaRow>();
        AreaRow? row = null;
        foreach (var line in interfaces.Split('\n').Select(l => l.Trim()))
        {
            if (line.Split(':', 2) is not [var key, var value]) continue;
            (key, value) = (key.Trim(), value.Trim());
            if (key == "Name" && value.Length > 0) rows.Add(row = new(("title", value)));
            else if (row is null || value.Length == 0) continue;
            else if (value.Length == 15 && value.All(char.IsAsciiDigit)) row.Put("imei", value);
            else if (Regex.IsMatch(key, "^(Provider|Anbieter)", RegexOptions.IgnoreCase) && !value.All(c => char.IsAsciiDigit(c))) row.Put("provider", value);
            else if (key.StartsWith("Firmware", StringComparison.OrdinalIgnoreCase)) row.Put("firmware", value);
        }
        if (rows.Count == 1 && Regex.Match(ready, @"\b(89\d{16,18}F?)\b", RegexOptions.IgnoreCase) is { Success: true } sim) rows[0].Put("sim", sim.Groups[1].Value.TrimEnd('F', 'f'));
        if (rows.Count == 1 && Regex.Match(ready, @"(\+\d{8,15})\b") is { Success: true } phone) rows[0].Put("phone", phone.Groups[1].Value);
        return rows;
    }

    private static List<AreaRow>? MobileLinux()
    {
        const string Tool = "/usr/bin/mmcli";
        if (!File.Exists(Tool)) return null;
        var rows = new List<AreaRow>();
        foreach (Match m in Regex.Matches(SystemTool.Run(Tool, "-L"), @"/Modem/(\d+)"))
        {
            JsonElement? modem;
            try { modem = At(JsonDocument.Parse(SystemTool.Run(Tool, "-m", m.Groups[1].Value, "-J")).RootElement, "modem"); } catch (JsonException) { continue; }
            var generic = At(modem, "generic");
            JsonElement? sim = null;
            if (Str(At(generic, "sim")) is { } path && path.Contains("/SIM/", StringComparison.Ordinal)) try { sim = At(JsonDocument.Parse(SystemTool.Run(Tool, "-i", path, "-J")).RootElement, "sim", "properties"); } catch (JsonException) { }
            string? Clean(JsonElement? e) => Str(e) is { } s && s != "--" ? s : null;
            var numbers = At(generic, "own-numbers") is { ValueKind: JsonValueKind.Array } own ? string.Join(", ", own.EnumerateArray().Select(x => x.ToString())) : null;
            rows.Add(new(("title", $"{Clean(At(generic, "manufacturer"))} {Clean(At(generic, "model"))}".Trim() is { Length: > 0 } name ? name : "Mobilfunkmodem"), ("imei", Clean(At(modem, "3gpp", "imei")) ?? Clean(At(generic, "equipment-identifier"))), ("sim", Clean(At(sim, "iccid"))), ("phone", numbers),
                ("provider", Clean(At(modem, "3gpp", "operator-name")) ?? Clean(At(sim, "operator-name"))), ("state", sim is null ? "Keine SIM" : Str(At(generic, "state")) == "connected" ? "Verbunden" : "SIM eingelegt"), ("tone", sim is null ? null : "ok"), ("firmware", Clean(At(generic, "revision")))));
        }
        return rows;
    }

    // ---- Zeitabgleich ----
    private static List<AreaRow> Time()
    {
        string? source = null, kind = null, note = null;
        DateTimeOffset? last = null;
        if (OperatingSystem.IsWindows())
        {
            var tool = Path.Combine(Environment.SystemDirectory, "w32tm.exe");
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\W32Time\Parameters");
            var type = key?.Text("Type");
            kind = type switch { "NT5DS" => "Aus der Domäne", "NTP" => "Fester Zeitserver", "AllSync" => "Domäne oder fester Zeitserver", "NoSync" => "Kein Abgleich eingerichtet", _ => type };
            source = SystemTool.Run(tool, "/query", "/source").Trim().Split(',')[0].Trim();
            // Ohne laufenden Dienst steht hier eine Fehlermeldung.
            if (source.Length == 0 || source.Contains(' ') || source.Contains("0x8", StringComparison.Ordinal)) { note = source.Contains("0x80070426", StringComparison.Ordinal) ? "Der Windows-Zeitdienst läuft nicht." : "Das Gerät nimmt gerade seine eigene Uhr."; source = type == "NTP" ? key?.Text("NtpServer")?.Split(' ')[0].Split(',')[0] : null; }
            using var format = Registry.CurrentUser.OpenSubKey(@"Control Panel\International");
            last = SyncTime(SystemTool.Run(tool, "/query", "/status"), format?.Text("sShortDate"), format?.Text("sTimeFormat"));
        }
        else if (OperatingSystem.IsMacOS())
        {
            var on = SystemTool.Run("/usr/sbin/systemsetup", "-getusingnetworktime").Contains("On", StringComparison.Ordinal);
            source = SystemTool.Run("/usr/sbin/systemsetup", "-getnetworktimeserver").Split(':').Last().Trim();
            kind = on ? "Fester Zeitserver" : "Kein Abgleich eingerichtet";
        }
        else (source, kind, note) = LinuxTime();
        var offset = source is { Length: > 0 } ? Offset(source) : null;
        var (state, tone) = Deviation(offset, source);
        return [new(("title", source is { Length: > 0 } ? source : "Kein Zeitserver"), ("state", state), ("tone", tone), ("kind", kind), ("last", last), ("note", note))];
    }

    private static (string? Source, string? Kind, string? Note) LinuxTime()
    {
        if (File.Exists("/usr/bin/chronyc") && SystemTool.Run("/usr/bin/chronyc", "-c", "-n", "tracking").Split(',') is { Length: > 3 } chrony && chrony[1].Length > 0) return (chrony[1], "chrony", null);
        var facts = SystemTool.Run("/usr/bin/timedatectl", "show").Split('\n').Select(l => l.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1].Trim());
        var sync = SystemTool.Run("/usr/bin/timedatectl", "show-timesync").Split('\n').Select(l => l.Split('=', 2)).Where(p => p.Length == 2).DistinctBy(p => p[0]).ToDictionary(p => p[0], p => p[1].Trim());
        if (facts.GetValueOrDefault("NTP") == "no") return (null, "Kein Abgleich eingerichtet", null);
        var server = sync.GetValueOrDefault("ServerName") is { Length: > 0 } name ? name : sync.GetValueOrDefault("ServerAddress") is { Length: > 0 } address ? address : null;
        var peer = server ?? Regex.Match(Read("/etc/ntpsec/ntp.conf") + Read("/etc/ntp.conf"), @"^\s*(?:server|pool)\s+(\S+)", RegexOptions.Multiline).Groups[1].Value;
        return (peer.Length > 0 ? peer : null, server is null ? peer.Length > 0 ? "ntpd" : facts.Count == 0 ? "Unbekannt" : "systemd-timesyncd" : "systemd-timesyncd", facts.GetValueOrDefault("NTPSynchronized") == "no" ? "Seit dem Start noch nicht abgeglichen." : null);
    }

    /// <summary>
    /// Siebte Zeile von „w32tm /query /status“. Die Beschriftung hängt von der Sprache ab, die Reihenfolge nicht. Datum und Uhrzeit stehen im Format
    /// des Kontos, unter dem der Agent läuft. .NET kennt es im Agent nicht (InvariantGlobalization), deshalb kommt es aus der Registrierung.
    /// </summary>
    internal static DateTimeOffset? SyncTime(string status, string? date, string? time)
    {
        if (date is not { Length: > 0 } || time is not { Length: > 0 } || status.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ElementAtOrDefault(6)?.Split(':', 2) is not [_, var value]) return null;
        static string Plain(string text) => new string(text.Where(c => c is not ('\u200e' or '\u200f')).Select(c => char.IsWhiteSpace(c) ? ' ' : c).ToArray()).Trim();
        return DateTime.TryParseExact(Plain(value), Plain($"{date} {time}"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AllowWhiteSpaces, out var at) ? at : null;
    }

    internal static (string Text, string? Tone) Deviation(TimeSpan? offset, string? source)
    {
        if (source is not { Length: > 0 }) return ("Kein Abgleich", "warn");
        if (offset is not { } o) return ("Zeitserver antwortet nicht", "warn");
        var seconds = Math.Abs(o.TotalSeconds);
        var text = seconds < 1 ? $"{seconds * 1000:0} ms" : seconds < 120 ? GermanNumbers.Text(seconds, "0.0") + " s" : $"{seconds / 60:0} min";
        // Ab fünf Minuten scheitert die Anmeldung an der Domäne.
        return (seconds < 0.05 ? text : text + (o > TimeSpan.Zero ? " nach" : " vor"), seconds < 2 ? "ok" : seconds < 60 ? "warn" : "bad");
    }

    /// <summary>Fragt den eingerichteten Zeitserver einmal selbst (SNTP). Positiv = die Uhr des Geräts geht nach.</summary>
    private static TimeSpan? Offset(string server)
    {
        try
        {
            var host = server.Trim('[', ']');
            var ip = IPAddress.TryParse(host, out var direct) ? direct : System.Net.Dns.GetHostAddresses(host).FirstOrDefault();
            if (ip is null) return null;
            using var socket = new Socket(ip.AddressFamily, SocketType.Dgram, ProtocolType.Udp) { ReceiveTimeout = 3000, SendTimeout = 3000 };
            socket.Connect(ip, 123);
            var packet = new byte[48];
            packet[0] = 0x23;
            var sent = DateTime.UtcNow;
            socket.Send(packet);
            var answer = new byte[48];
            if (socket.Receive(answer) < 48 || (answer[0] & 7) != 4) return null;
            return NtpOffset(answer, sent, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException) { return null; }
    }

    internal static TimeSpan? NtpOffset(byte[] answer, DateTime sent, DateTime received)
    {
        static DateTime At(byte[] b, int i) => new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(i))).AddSeconds(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(i + 4)) / 4294967296.0);
        // Stufe 0 heißt: Der Server hat selbst keine Zeit.
        if (answer[1] == 0) return null;
        return new TimeSpan(((At(answer, 32) - sent).Ticks + (At(answer, 40) - received).Ticks) / 2);
    }
}
