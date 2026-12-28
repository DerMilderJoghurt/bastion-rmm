using System.Globalization;
using Bastion.Server.Snmp;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Checks.Server;

/// <summary>
/// Liest aus den gespeicherten SNMP-Werten, was Checks brauchen. Zuerst die Standard-MIBs, dann die Nummern der Hersteller, bei denen der Standard nichts sagt:
/// Synology, QNAP, MikroTik, Cisco, HPE und APC. WatchGuard steht in <see cref="WatchGuardFacts"/>.
/// </summary>
public static class SnmpFacts
{
    private const string Mib2 = "1.3.6.1.2.1", Vendor = "1.3.6.1.4.1";
    internal const string Synology = Vendor + ".6574";
    private const string Host = Mib2 + ".25", Ucd = Vendor + ".2021", Entity = Mib2 + ".47.1.1.1.1", Sensor = Mib2 + ".99.1.1.1",
        Qnap = Vendor + ".24681.1.3", MikroTik = Vendor + ".14988.1.1", Cisco = Vendor + ".9.9", Hpe = Vendor + ".11.2.14.11.1.2.6.1", Apc = Vendor + ".318.1.1.1", Ups = Mib2 + ".33.1", Printer = Mib2 + ".43";

    /// <summary>Sekunden seit dem Start des Geräts (hrSystemUptime). sysUpTime zählt dagegen ab dem Start von SNMP, und das startet manches Gerät bei jeder Änderung neu.</summary>
    public static long? Uptime(SnmpReading r) => r.Number(Host + ".1.1.0") is > 0 and var ticks ? (long)(ticks / 100) : null;

    public static double? Cpu(SnmpReading r)
    {
        if (r.NumbersOf(Host + ".3.3.1.2") is { Count: > 0 } cores) return Percent(cores.Values.Average());
        if (r.Number(Ucd + ".11.11.0") is { } idle) return Percent(100 - idle);
        if (r.NumbersOf(Cisco + ".109.1.1.1.1.8") is { Count: > 0 } cisco) return Percent(cisco.Values.Max());
        return Percent(r.Number(Qnap + ".1.0"));
    }
    private static double? Percent(double? value) => value is >= 0 and <= 100 ? value : null;

    /// <summary>Belegter Arbeitsspeicher in Prozent. Zwischenspeicher zählt nicht als belegt, wo das Gerät ihn nennt.</summary>
    public static double? Memory(SnmpReading r)
    {
        if (r.Number(Ucd + ".4.5.0") is > 0 and var total && r.Number(Ucd + ".4.6.0") is { } free)
            return Percent(100 * (1 - (free + (r.Number(Ucd + ".4.14.0") ?? 0) + (r.Number(Ucd + ".4.15.0") ?? 0)) / total));
        if (Storage(r).FirstOrDefault(s => s.Ram) is { Total: > 0 } ram) return Percent(100.0 * ram.Used / ram.Total);
        var (used, left) = (r.NumbersOf(Cisco + ".48.1.1.1.5"), r.NumbersOf(Cisco + ".48.1.1.1.6"));
        return used.Where(u => left.ContainsKey(u.Key) && u.Value + left[u.Key] > 0).Select(u => Percent(100 * u.Value / (u.Value + left[u.Key]))).FirstOrDefault();
    }

    /// <summary>Alle Temperaturen in °C mit ihrem Namen.</summary>
    public static IReadOnlyList<(string Name, double Value)> Temperatures(SnmpReading r)
    {
        List<(string Name, double Value)> list = [];
        void Add(string? name, double? value, double divide = 1) { if (value / divide is > 0 and < 200 and var t) list.Add((string.IsNullOrWhiteSpace(name) ? "Gerät" : name.Trim(), Math.Round(t, 1))); }
        var names = r.Column(Entity + ".7");
        foreach (var (row, value) in Sensors(r, 8)) Add(names.GetValueOrDefault(row), value);
        var chips = r.Column(Ucd + ".13.16.2.1.2");
        foreach (var (row, value) in r.NumbersOf(Ucd + ".13.16.2.1.3")) Add(chips.GetValueOrDefault(row), value, 1000);
        var (label, unit) = (r.Column(MikroTik + ".3.100.1.2"), r.Column(MikroTik + ".3.100.1.4"));
        foreach (var (row, value) in r.NumbersOf(MikroTik + ".3.100.1.3")) if (unit.GetValueOrDefault(row) == "1") Add(label.GetValueOrDefault(row), value);
        if (label.Count == 0) Add(null, r.Number(MikroTik + ".3.10.0"), 10);
        Add(null, r.Number(Synology + ".1.2.0"));
        Add("CPU", r.Number(Qnap + ".5.0"));
        Add("System", r.Number(Qnap + ".6.0"));
        var places = r.Column(Cisco + ".13.1.3.1.2");
        foreach (var (row, value) in r.NumbersOf(Cisco + ".13.1.3.1.3")) Add(places.GetValueOrDefault(row), value);
        return list;
    }

    /// <summary>Fühler nach dem Standard (ENTITY-SENSOR-MIB), schon umgerechnet. Art 8 ist °C, 10 ist Umdrehungen je Minute.</summary>
    private static IEnumerable<(string Row, double Value)> Sensors(SnmpReading r, int kind)
    {
        var (types, scales, precisions, states) = (r.NumbersOf(Sensor + ".1"), r.NumbersOf(Sensor + ".2"), r.NumbersOf(Sensor + ".3"), r.NumbersOf(Sensor + ".5"));
        foreach (var (row, value) in r.NumbersOf(Sensor + ".4"))
            if (types.GetValueOrDefault(row) == kind && states.GetValueOrDefault(row, 1) == 1)
                yield return (row, value * Math.Pow(1000, scales.GetValueOrDefault(row, 9) - 9) / Math.Pow(10, precisions.GetValueOrDefault(row)));
    }

    /// <summary>Lüfter und Netzteile.</summary>
    public static IReadOnlyList<DevicePartDto> Parts(SnmpReading r)
    {
        List<DevicePartDto> list = [];
        void Cisc(string kind, string table)
        {
            var names = r.Column(table + ".2");
            // 1 in Ordnung, 2 Warnung, 3 kritisch, 4 abgeschaltet, 5 nicht vorhanden, 6 defekt
            foreach (var (row, state) in r.NumbersOf(table + ".3"))
                if (state != 5) list.Add(new(kind, Name(names.GetValueOrDefault(row), kind, row), state switch { 1 => "in Ordnung", 2 => "Warnung", 3 => "kritisch", 4 => "abgeschaltet", _ => "defekt" }, state switch { 1 => "ok", 2 or 4 => "warn", _ => "bad" }));
        }
        Cisc("fan", Cisco + ".13.1.4.1");
        Cisc("power", Cisco + ".13.1.5.1");
        // HPE: 2 defekt, 3 Warnung, 4 in Ordnung
        var labels = r.Column(Hpe + ".7");
        foreach (var (row, state) in r.NumbersOf(Hpe + ".4"))
            if (state is >= 2 and <= 4 && labels.GetValueOrDefault(row) is { } label && (label.Contains("fan", StringComparison.OrdinalIgnoreCase) || label.Contains("power", StringComparison.OrdinalIgnoreCase)))
                list.Add(new(label.Contains("fan", StringComparison.OrdinalIgnoreCase) ? "fan" : "power", label.Trim(), state == 4 ? "in Ordnung" : state == 3 ? "Warnung" : "defekt", state == 4 ? "ok" : state == 3 ? "warn" : "bad"));
        void One(string kind, string name, string oid) { if (r.Number(oid) is (1 or 2) and var state) list.Add(new(kind, name, state == 1 ? "in Ordnung" : "defekt", state == 1 ? "ok" : "bad")); }
        One("power", "Netzteil", Synology + ".1.3.0");
        One("fan", "Gehäuselüfter", Synology + ".1.4.1.0");
        One("fan", "CPU-Lüfter", Synology + ".1.4.2.0");
        // ENTITY-STATE-MIB: Klasse 6 ist ein Netzteil, 7 ein Lüfter. 2 heißt außer Betrieb.
        var (kinds, titles) = (r.NumbersOf(Entity + ".5"), r.Column(Entity + ".7"));
        foreach (var (row, state) in r.NumbersOf(Mib2 + ".131.1.1.1.3"))
            if (kinds.GetValueOrDefault(row) is (6 or 7) and var kind && state is 2 or 3) list.Add(new(kind == 7 ? "fan" : "power", Name(titles.GetValueOrDefault(row), kind == 7 ? "fan" : "power", row), state == 3 ? "in Ordnung" : "außer Betrieb", state == 3 ? "ok" : "bad"));
        return list;
    }
    private static string Name(string? name, string kind, string row) => string.IsNullOrWhiteSpace(name) ? (kind == "fan" ? "Lüfter " : kind == "power" ? "Netzteil " : "") + row.Split('.')[^1] : name.Trim();

    public sealed record StorageRow(string Name, long Total, long Used, bool Ram, bool Disk);

    /// <summary>Speicher nach HOST-RESOURCES-MIB.</summary>
    public static IReadOnlyList<StorageRow> Storage(SnmpReading r)
    {
        var (types, names, units, used) = (r.Column(Host + ".2.3.1.2"), r.Column(Host + ".2.3.1.3"), r.NumbersOf(Host + ".2.3.1.4"), r.NumbersOf(Host + ".2.3.1.6"));
        // Große Laufwerke laufen in den 32 Bit der MIB über und stehen dann negativ da.
        static double Whole(double n) => n < 0 ? n + 4294967296.0 : n;
        return [.. r.NumbersOf(Host + ".2.3.1.5").Where(s => s.Value != 0 && units.ContainsKey(s.Key)).Select(s => new StorageRow(names.GetValueOrDefault(s.Key)?.Trim() ?? s.Key, (long)(Whole(s.Value) * units[s.Key]), (long)(Whole(used.GetValueOrDefault(s.Key)) * units[s.Key]),
            types.GetValueOrDefault(s.Key)?.EndsWith("25.2.1.2", StringComparison.Ordinal) == true, types.GetValueOrDefault(s.Key)?.EndsWith("25.2.1.4", StringComparison.Ordinal) == true))];
    }

    /// <summary>Laufwerke eines Geräts, ohne die kleinen des Systems.</summary>
    public static IReadOnlyList<VolumeDto> Volumes(SnmpReading r)
    {
        var (names, free, total) = (r.Column(Synology + ".3.1.1.2"), r.NumbersOf(Synology + ".3.1.1.4"), r.NumbersOf(Synology + ".3.1.1.5"));
        if (total.Count > 0) return [.. total.Where(t => t.Value > 0 && free.ContainsKey(t.Key)).Select(t => new VolumeDto(names.GetValueOrDefault(t.Key) ?? t.Key, (long)t.Value, (long)free[t.Key]))];
        return [.. Storage(r).Where(s => s is { Disk: true, Total: >= 1L << 30 } && !Inside(s.Name)).Select(s => new VolumeDto(s.Name, s.Total, Math.Max(0, s.Total - s.Used)))];
    }
    private static bool Inside(string name) => new[] { "/dev", "/run", "/proc", "/sys", "/mnt/HDA_ROOT", "/mnt/ext", "/tmp", "/var/lib/docker", "/snap" }.Any(p => name.Equals(p, StringComparison.Ordinal) || name.StartsWith(p + "/", StringComparison.Ordinal));

    /// <summary>Festplatten und Speicherverbünde eines NAS.</summary>
    public static IReadOnlyList<DevicePartDto> Disks(SnmpReading r)
    {
        List<DevicePartDto> list = [];
        var (names, models) = (r.Column(Synology + ".2.1.1.2"), r.Column(Synology + ".2.1.1.3"));
        foreach (var (row, state) in r.NumbersOf(Synology + ".2.1.1.5"))
            list.Add(new("disk", $"{names.GetValueOrDefault(row) ?? row} {models.GetValueOrDefault(row)}".Trim(), state switch { 1 => "in Ordnung", 2 => "nicht eingerichtet", 3 => "nicht eingerichtet", 4 => "Systempartition beschädigt", _ => "ausgefallen" }, state switch { 1 or 2 or 3 => "ok", 4 => "warn", _ => "bad" }));
        var arrays = r.Column(Synology + ".3.1.1.2");
        foreach (var (row, state) in r.NumbersOf(Synology + ".3.1.1.3"))
            list.Add(new("raid", arrays.GetValueOrDefault(row) ?? row, state switch { 1 => "in Ordnung", 2 => "wird repariert", 11 => "eingeschränkt", 12 => "ausgefallen", _ => "wird bearbeitet" }, state switch { 2 => "warn", 11 or 12 => "bad", _ => "ok" }));
        // QNAP: 0 bereit, -5 leer, -6 ungültig, -9 Lesefehler, -4 unbekannt
        var (slots, smart) = (r.Column(Qnap + ".11.1.2"), r.Column(Qnap + ".11.1.7"));
        foreach (var (row, state) in r.NumbersOf(Qnap + ".11.1.4"))
        {
            if (state == -5) continue;
            var health = smart.GetValueOrDefault(row)?.Trim();
            var broken = state is -6 or -9 || health is { Length: > 0 } && (health.Contains("abnormal", StringComparison.OrdinalIgnoreCase) || health.Contains("fail", StringComparison.OrdinalIgnoreCase) || health.Contains("error", StringComparison.OrdinalIgnoreCase));
            var warned = health?.Contains("warning", StringComparison.OrdinalIgnoreCase) == true;
            list.Add(new("disk", slots.GetValueOrDefault(row)?.Trim() ?? row, broken ? "defekt" : warned ? "Warnung" : "in Ordnung", broken ? "bad" : warned ? "warn" : "ok"));
        }
        var volumes = r.Column(Qnap + ".17.1.2");
        foreach (var (row, state) in r.Column(Qnap + ".17.1.6"))
        {
            var fine = state.Trim().Equals("Ready", StringComparison.OrdinalIgnoreCase);
            var busy = state.Contains("ing", StringComparison.OrdinalIgnoreCase);
            list.Add(new("raid", volumes.GetValueOrDefault(row)?.Trim() ?? row, fine ? "in Ordnung" : state.Trim(), fine ? "ok" : busy ? "warn" : "bad"));
        }
        return list;
    }

    /// <summary>Was ein Gerät selbst über seine Firmware sagt.</summary>
    /// <param name="Newer">null = das Gerät sagt nicht, ob es eine neue gibt.</param>
    public sealed record FirmwareFact(string? Version, bool? Newer, string? NewVersion = null);
    public static FirmwareFact? Firmware(SnmpReading r)
    {
        if (r.Text(Synology + ".1.5.3.0") is { } dsm) return new(dsm, r.Number(Synology + ".1.5.4.0") switch { 1 => true, 2 => false, _ => null });
        if (r.Text(MikroTik + ".4.4.0") is { } router)
            return r.Text(MikroTik + ".7.4.0") is { } boot && r.Text(MikroTik + ".7.7.0") is { Length: > 0 } next && next != boot ? new(router, true, $"RouterBOOT {next}") : new(router, null);
        if (WatchGuardFacts.Version(r) is { } fireware) return new(fireware.Number, null);
        return r.Column(Entity + ".10").Where(v => v.Value.Trim().Length > 0).OrderBy(v => v.Key.Length).Select(v => new FirmwareFact(v.Value.Trim(), null)).FirstOrDefault()
            ?? r.Column(Entity + ".9").Where(v => v.Value.Trim().Length > 0).OrderBy(v => v.Key.Length).Select(v => new FirmwareFact(v.Value.Trim(), null)).FirstOrDefault();
    }

    /// <param name="Battery">Die USV läuft gerade auf Batterie.</param>
    /// <param name="Minutes">Restlaufzeit.</param>
    public sealed record UpsFact(bool Battery, bool Bypass, bool Low, bool Replace, double? Charge, double? Load, double? Minutes, double? Temperature);
    public static UpsFact? Power(SnmpReading r)
    {
        var (state, output, apc) = (r.Number(Ups + ".2.1.0"), r.Number(Ups + ".4.1.0"), r.Number(Apc + ".4.1.1.0"));
        if (state is null && output is null && apc is null) return null;
        double? Max(string column) => r.NumbersOf(column) is { Count: > 0 } list ? list.Values.Max() : null;
        return new(output == 5 || apc is 3 || r.Number(Ups + ".2.2.0") > 0, output == 4 || apc is 6 or 9 or 10, state is 3 or 4 || r.Number(Apc + ".2.1.1.0") is 3 or 4, r.Number(Apc + ".2.2.4.0") == 2 || state == 4,
            r.Number(Ups + ".2.4.0") ?? r.Number(Apc + ".2.2.1.0"), Max(Ups + ".4.4.1.5") ?? r.Number(Apc + ".4.2.3.0"), r.Number(Ups + ".2.3.0") ?? r.Number(Apc + ".2.2.3.0") / 6000, r.Number(Ups + ".2.7.0") ?? r.Number(Apc + ".2.2.2.0"));
    }

    /// <param name="Percent">null = der Drucker nennt nur „vorhanden“ oder nichts.</param>
    /// <param name="Waste">Resttonerbehälter: Er wird voll statt leer.</param>
    public sealed record SupplyFact(string Name, double? Percent, bool Waste, bool Empty);
    public static IReadOnlyList<SupplyFact> Supplies(SnmpReading r)
    {
        var (names, most, kinds) = (r.Column(Printer + ".11.1.1.6"), r.NumbersOf(Printer + ".11.1.1.8"), r.NumbersOf(Printer + ".11.1.1.4"));
        return [.. r.NumbersOf(Printer + ".11.1.1.9").Select(l =>
        {
            var full = most.GetValueOrDefault(l.Key);
            double? percent = l.Value >= 0 && full > 0 ? Math.Clamp(100 * l.Value / full, 0, 100) : null;
            // Klasse 4 ist ein Behälter, der sich füllt. Der Füllstand steht dort als freier Rest.
            return new SupplyFact(names.GetValueOrDefault(l.Key)?.Trim(' ', '\0') is { Length: > 0 } name ? name : $"Verbrauchsmaterial {l.Key.Split('.')[^1]}", percent, kinds.GetValueOrDefault(l.Key) == 4, l.Value == 0);
        })];
    }

    /// <summary>Störungen des Druckers in Worten. Der Text mit „bad“ hält ihn an.</summary>
    public static IReadOnlyList<(string Text, bool Stops)> PrinterFaults(SnmpReading r)
    {
        List<(string, bool)> list = [];
        foreach (var value in r.Column(Host + ".3.5.1.2").Values)
        {
            var bits = Bytes(value);
            bool On(int bit) => bits.Length > bit / 8 && (bits[bit / 8] & 0x80 >> bit % 8) != 0;
            foreach (var (bit, text, stops) in new[] { (1, "Kein Papier", true), (3, "Kein Toner", true), (4, "Klappe offen", true), (5, "Papierstau", true), (6, "Drucker ist offline", true), (7, "Wartung nötig", false), (8, "Papierfach fehlt", true), (9, "Ausgabefach fehlt", true), (10, "Toner fehlt", true), (11, "Ausgabefach fast voll", false), (12, "Ausgabefach voll", true) })
                if (On(bit)) list.Add((text, stops));
        }
        return list;
    }

    /// <summary>Rohe Bytes stehen je nach Inhalt als Hex oder als Text da.</summary>
    internal static byte[] Bytes(string value)
    {
        var hex = value.Replace(" ", "", StringComparison.Ordinal).Replace(":", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal);
        if (hex.Length >= 2 && hex.Length % 2 == 0 && hex.All(char.IsAsciiHexDigit)) return Convert.FromHexString(hex);
        return [.. value.Select(c => (byte)c)];
    }

    /// <summary>PoE je Netzteil: Leistung, die es hat, und die, die es gerade abgibt, in Watt.</summary>
    public static IReadOnlyList<(string Name, double Limit, double Used, bool Faulty)> Poe(SnmpReading r)
    {
        var (used, state) = (r.NumbersOf(Mib2 + ".105.1.3.1.1.4"), r.NumbersOf(Mib2 + ".105.1.3.1.1.3"));
        return [.. r.NumbersOf(Mib2 + ".105.1.3.1.1.2").Where(p => p.Value > 0).Select(p => ("PoE " + p.Key, p.Value, used.GetValueOrDefault(p.Key), state.GetValueOrDefault(p.Key) == 3))];
    }
    /// <summary>Anschlüsse, an denen PoE eine Störung meldet.</summary>
    public static IReadOnlyList<string> PoeFaults(SnmpReading r) => [.. r.NumbersOf(Mib2 + ".105.1.1.1.6").Where(p => p.Value == 4).Select(p => p.Key.Split('.')[^1])];
    /// <summary>So oft hat sich der Aufbau des Netzes laut Spanning Tree geändert.</summary>
    public static double? TopologyChanges(SnmpReading r) => r.Number(Mib2 + ".17.2.4.0");

    /// <summary>Verbundene WLAN-Geräte, null = das Gerät nennt sie nicht.</summary>
    public static double? WlanClients(SnmpReading r)
    {
        if (r.NumbersOf(Vendor + ".41112.1.6.1.2.1.8") is { Count: > 0 } ubiquiti) return ubiquiti.Values.Sum();
        if (r.NumbersOf(MikroTik + ".1.3.1.6") is { Count: > 0 } mikrotik) return mikrotik.Values.Sum();
        return null;
    }
    /// <summary>Access-Points, die der Controller als getrennt führt. 1 heißt verbunden.</summary>
    public static IReadOnlyList<string>? LostAccessPoints(SnmpReading r)
    {
        const string cisco = Vendor + ".14179.2.2.1.1";
        var names = r.Column(cisco + ".3");
        return names.Count == 0 ? null : [.. r.NumbersOf(cisco + ".6").Where(s => s.Value != 1).Select(s => names.GetValueOrDefault(s.Key) ?? s.Key)];
    }

    /// <summary>IP-Adressen und MAC-Adressen, die das Gerät gerade kennt.</summary>
    public static IReadOnlyList<(string Ip, string Mac)> Neighbours(SnmpReading r) => [.. r.Column(Mib2 + ".4.22.1.2").Select(v => (Ip: string.Join('.', v.Key.Split('.').TakeLast(4)), Mac: MacOf(v.Value))).Where(v => v.Mac is not null).Select(v => (v.Ip, v.Mac!))];

    internal static string? MacOf(string value) => Bytes(value) is { Length: 6 } b && b.Any(x => x != 0) && b.Any(x => x != 0xff) ? string.Join(':', b.Select(x => x.ToString("X2", CultureInfo.InvariantCulture))) : null;
}
