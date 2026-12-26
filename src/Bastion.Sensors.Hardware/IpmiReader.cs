using System.Text;

namespace Bastion.Sensors.Hardware;

/// <summary>Beantwortet IPMI-Befehle. Die Tests spielen damit Aufzeichnungen ab.</summary>
internal interface IIpmi
{
    /// <summary>Ein Befehl. Code 0 = in Ordnung.</summary>
    Task<(byte Code, byte[] Data)> CommandAsync(byte function, byte command, byte[] data, CancellationToken ct, byte lun = 0);
}

/// <summary>Beschreibung eines Fühlers aus dem Sensor Data Repository (IPMI 2.0, Kapitel 43).</summary>
/// <param name="Type">Was er misst, siehe Tabelle 42-3: 1 Temperatur, 2 Spannung, 4 Lüfter, 8 Netzteil …</param>
/// <param name="Event">1 = Messwert mit Schwellen, 0x6F = Zustände, die zum Typ gehören, sonst allgemeine Zustände.</param>
internal sealed record Probe(byte Number, byte Lun, byte Type, byte Event, string Name, byte Units1 = 0, byte Units2 = 0, byte Linear = 0, int M = 0, int B = 0, int ExpB = 0, int ExpR = 0)
{
    public bool Percent => (Units1 & 1) != 0;

    /// <summary>null, wenn sich der Wert so nicht umrechnen lässt.</summary>
    public double? Convert(byte raw)
    {
        double x = (Units1 >> 6) switch { 1 => (raw & 0x80) != 0 ? -(byte)~raw : raw, 2 => (sbyte)raw, 3 => double.NaN, _ => raw };
        var y = (M * x + B * Math.Pow(10, ExpB)) * Math.Pow(10, ExpR);
        y = (Linear & 0x7F) switch
        {
            0 => y, 1 => Math.Log(y), 2 => Math.Log10(y), 3 => Math.Log2(y), 4 => Math.Exp(y), 5 => Math.Pow(10, y), 6 => Math.Pow(2, y),
            7 => 1 / y, 8 => y * y, 9 => y * y * y, 10 => Math.Sqrt(y), 11 => Math.Cbrt(y), _ => double.NaN,
        };
        return double.IsFinite(y) ? y : null;
    }

    public static Probe? Parse(byte[] r)
    {
        // Nur Fühler der Karte selbst (0x20). Andere hängen an Nebenprozessoren, die über LAN meist nicht antworten.
        if (r.Length < 32 || r[3] is not (1 or 2) || r[5] != 0x20) return null;
        var full = r[3] == 1;
        var name = Texts.Read(r, full ? 47 : 31);
        static int Signed(int value, int bits) => value >= 1 << (bits - 1) ? value - (1 << bits) : value;
        return !full || r.Length < 48
            ? new(r[7], (byte)(r[6] & 3), r[12], r[13], name, r[20], r[21])
            : new(r[7], (byte)(r[6] & 3), r[12], r[13], name, r[20], r[21], r[23], Signed(r[24] | (r[25] & 0xC0) << 2, 10), Signed(r[26] | (r[27] & 0xC0) << 2, 10), Signed(r[29] & 0xF, 4), Signed(r[29] >> 4, 4));
    }
}

/// <summary>Texte in SDR und FRU, mit einem Byte für Art und Länge davor.</summary>
internal static class Texts
{
    private const string Bcd = "0123456789 -.   ";

    public static string Read(byte[] data, int at)
    {
        if (at >= data.Length) return "";
        var (kind, length) = (data[at] >> 6, data[at] & 0x3F);
        var text = data.AsSpan(at + 1, Math.Min(length, data.Length - at - 1));
        var b = new StringBuilder();
        switch (kind)
        {
            case 1: foreach (var x in text) b.Append(Bcd[x >> 4]).Append(Bcd[x & 0xF]); break;
            case 2:
                for (var i = 0; i < text.Length * 8 / 6; i++)
                {
                    var bits = text[i * 6 / 8] | (i * 6 / 8 + 1 < text.Length ? text[i * 6 / 8 + 1] << 8 : 0);
                    b.Append((char)(0x20 + (bits >> i * 6 % 8 & 0x3F)));
                }
                break;
            case 3: b.Append(Encoding.Latin1.GetString(text)); break;
        }
        return Text.Clean(b.ToString()) ?? "";
    }
}

/// <summary>Was Zustände bedeuten (IPMI 2.0, Tabellen 42-2 und 42-3). Nur die, an denen etwas nicht stimmt.</summary>
internal static class States
{
    public static string? KindOf(byte type) => type switch { 0x01 => Kinds.Temperature, 0x02 or 0x03 => Kinds.Voltage, 0x04 => Kinds.Fan, 0x07 => Kinds.Processor, 0x08 or 0x09 => Kinds.Power, 0x0C => Kinds.Memory, 0x0D => Kinds.Drive, 0x29 => Kinds.Battery, _ => null };

    public static (Level Level, string Text)? Of(byte type, byte kind, int bit) => kind switch
    {
        0x6F => (type, bit) switch
        {
            (0x07, 0) => (Level.Bad, "interner Fehler"),
            (0x07, 1) => (Level.Bad, "wegen Überhitzung abgeschaltet"),
            (0x07, 2 or 3 or 4) => (Level.Bad, "Fehler beim Selbsttest"),
            (0x07, 5) => (Level.Bad, "falsch bestückt"),
            (0x07, 6 or 11) => (Level.Bad, "nicht behebbarer Fehler"),
            (0x08, 1) => (Level.Bad, "ausgefallen"),
            (0x08, 2) => (Level.Warn, "Ausfall angekündigt"),
            (0x08, 3 or 4 or 5) => (Level.Bad, "kein Strom"),
            (0x08, 6) => (Level.Warn, "passt nicht zu den anderen"),
            (0x0C, 1) => (Level.Bad, "nicht behebbarer Fehler"),
            (0x0C, 2 or 3) => (Level.Bad, "Fehler gemeldet"),
            (0x0C, 4) => (Level.Bad, "abgeschaltet"),
            (0x0C, 5) => (Level.Warn, "viele behobene Fehler"),
            (0x0C, 7) => (Level.Warn, "falsch bestückt"),
            (0x0C, 10) => (Level.Bad, "zu heiß"),
            (0x0D, 1) => (Level.Bad, "ausgefallen"),
            (0x0D, 2) => (Level.Warn, "Ausfall angekündigt"),
            (0x0D, 5) => (Level.Warn, "RAID nicht vollständig"),
            (0x0D, 6) => (Level.Bad, "RAID ausgefallen"),
            (0x0D, 7) => (Level.Warn, "wird wiederhergestellt"),
            (0x0D, 8) => (Level.Bad, "Wiederherstellung abgebrochen"),
            (0x29, 0) => (Level.Warn, "schwach"),
            (0x29, 1) => (Level.Bad, "ausgefallen"),
            _ => null,
        },
        // Ausfall angekündigt
        0x04 when bit == 1 => (Level.Warn, "Ausfall angekündigt"),
        // Schweregrad
        0x07 => bit switch { 1 or 4 => (Level.Warn, "Warnung"), 2 or 3 or 5 or 6 => (Level.Bad, "Störung"), _ => null },
        // Redundanz
        0x0B => bit switch { 1 or 2 or 3 or 4 => (Level.Warn, "verloren"), 5 => (Level.Bad, "zu wenige in Betrieb"), _ => null },
        _ => null,
    };

    /// <summary>Überschrittene Schwelle in einem Protokolleintrag. Gerade Nummern heißen „darunter gefallen“, ungerade „darüber gestiegen“.</summary>
    public static (Level Level, string Text)? Threshold(byte type, int bit) => (type, bit) switch
    {
        (0x04, 0) => (Level.Warn, "dreht zu langsam"),
        (0x04, 2 or 4) => (Level.Bad, "dreht zu langsam"),
        (0x01, 7) => (Level.Warn, "zu heiß"),
        (0x01, 9 or 11) => (Level.Bad, "zu heiß"),
        (_, 0) => (Level.Warn, "zu niedrig"),
        (_, 2 or 4) => (Level.Bad, "zu niedrig"),
        (_, 7) => (Level.Warn, "zu hoch"),
        (_, 9 or 11) => (Level.Bad, "zu hoch"),
        _ => null,
    };
}

/// <summary>Liest den Zustand über IPMI. Das Gegenstück im Agent für Linux und Mac steht in unix/bmc/ipmiread.go.</summary>
internal static class IpmiReader
{
    private const byte Chassis = 0x00, Sensor = 0x04, App = 0x06, Storage = 0x0A, Group = 0x2C;
    private const int MostRecords = 1000, MostEvents = 128, Last = 0xFFFF;

    public static async Task<Machine> ReadAsync(IIpmi card, CancellationToken ct)
    {
        var m = new Machine { Way = "IPMI" };
        var id = await card.AskAsync(App, 0x01, [], ct, least: 11) ?? throw new CardException("Die Karte gibt über IPMI nichts heraus. Darf der Benutzer lesen?");
        m.Firmware = $"{id[2] & 0x7F}.{id[3] >> 4}{id[3] & 0xF}";
        m.Maker = MakerOf(id[6] | id[7] << 8 | (id[8] & 0xF) << 16);
        await BoardAsync(card, m, ct);
        m.Card = RedfishReader.CardOf(m.Maker);

        if (await card.AskAsync(Chassis, 0x01, [], ct, least: 3) is { } state)
        {
            m.Off = (state[0] & 1) == 0;
            if ((state[0] & 0x02) != 0) m.Add(Kinds.Power, "", Level.Bad, "überlastet");
            if ((state[0] & 0x18) != 0) m.Add(Kinds.Power, "", Level.Bad, "Störung");
        }
        var probes = await ProbesAsync(card, m, ct);
        foreach (var probe in probes) await ProbeAsync(card, m, probe, ct);
        // Die Sammelmeldung des Gehäuses zählt nur, wenn kein Fühler schon mehr sagt.
        if (await card.AskAsync(Chassis, 0x01, [], ct, least: 3) is { } sum)
        {
            if ((sum[2] & 0x04) != 0) m.Sum(Kinds.Drive, "", Level.Bad, "ausgefallen");
            if ((sum[2] & 0x08) != 0) m.Sum(Kinds.Fan, "", Level.Bad, "Kühlung gestört");
        }
        if (await card.AskAsync(Group, 0x02, [0xDC, 1, 0, 0], ct, least: 3) is { } power && (power[1] | power[2] << 8) is > 0 and var watts) m.Watts = watts;
        await LogAsync(card, m, probes, ct);
        return m;
    }

    /// <summary>null bei jedem Fehler der Karte.</summary>
    private static async Task<byte[]?> AskAsync(this IIpmi card, byte function, byte command, byte[] data, CancellationToken ct, byte lun = 0, int least = 0)
        => await card.CommandAsync(function, command, data, ct, lun) is (0, var answer) && answer.Length >= least ? answer : null;

    private static string? MakerOf(int id) => id switch { 11 or 47196 => "HPE", 674 => "Dell", 10368 => "Fujitsu", 2 or 20301 => "IBM", 19046 => "Lenovo", 10876 or 47488 => "Supermicro", 343 => "Intel", 5771 => "Cisco", 2623 => "ASUS", 15370 => "Gigabyte", 49622 => "ASRock Rack", 42817 => "OpenBMC", 2011 => "Huawei", _ => null };

    // ---- Name und Seriennummer ----

    private static async Task BoardAsync(IIpmi card, Machine m, CancellationToken ct)
    {
        if (await card.AskAsync(Storage, 0x10, [0], ct, least: 3) is not { } info) return;
        var (size, words) = (Math.Min(info[0] | info[1] << 8, 4096), (info[2] & 1) != 0);
        List<byte> data = [];
        while (data.Count < size)
        {
            var at = words ? data.Count / 2 : data.Count;
            var part = await card.AskAsync(Storage, 0x11, [0, (byte)at, (byte)(at >> 8), (byte)(words ? 8 : 16)], ct, least: 2);
            if (part is null || part[0] == 0) break;
            data.AddRange(part.Skip(1));
        }
        Board([.. data], m);
    }

    internal static void Board(byte[] fru, Machine m)
    {
        if (fru.Length < 8 || fru[0] != 1) return;
        // Bereich „Produkt“: Hersteller, Name, Teilenummer, Version, Seriennummer. Fehlt er, tut es der Bereich „Platine“.
        var (product, board) = (Fields(fru, fru[4] * 8, 3), Fields(fru, fru[3] * 8, 6));
        string? Pick(List<string> list, int i) => i < list.Count && list[i].Length > 0 ? list[i] : null;
        m.Maker ??= Pick(product, 0) ?? Pick(board, 0);
        m.Model = Pick(product, 1) ?? Pick(board, 1);
        m.Serial = Pick(product, 4) ?? Pick(board, 2);
    }

    private static List<string> Fields(byte[] fru, int start, int skip)
    {
        List<string> list = [];
        if (start == 0) return list;
        for (var at = start + skip; at < fru.Length && fru[at] != 0xC1 && list.Count < 8; at += 1 + (fru[at] & 0x3F)) list.Add(Texts.Read(fru, at));
        return list;
    }

    // ---- Fühler ----

    private static async Task<List<Probe>> ProbesAsync(IIpmi card, Machine m, CancellationToken ct)
    {
        List<Probe> list = [];
        // Fast alle führen ein eigenes Verzeichnis. Einige wenige geben nur die Fühler der Karte selbst heraus.
        foreach (var (function, reserve, read) in new[] { (Storage, (byte)0x22, (byte)0x23), (Sensor, (byte)0x22, (byte)0x21) })
        {
            byte[] hold = [0, 0];
            var (id, chunk) = (0, 32);
            for (var n = 0; n < MostRecords && id != Last; n++)
            {
                var (record, next) = await RecordAsync();
                if (record is null) { if (n > 0) m.Missed.Add("Fühler"); break; }
                if (Probe.Parse(record) is { } probe && !list.Exists(p => (p.Number, p.Lun) == (probe.Number, probe.Lun))) list.Add(probe);
                if (next == id) break;
                id = next;
            }
            if (list.Count > 0) return list;

            async Task<(byte[]? Record, int Next)> RecordAsync()
            {
                List<byte> data = [];
                var (next, size) = (Last, 5);
                for (var tries = 0; data.Count < size && tries < 100; tries++)
                {
                    var want = data.Count < 5 ? 5 - data.Count : Math.Min(chunk, size - data.Count);
                    var (code, part) = await card.CommandAsync(function, read, [.. hold, (byte)id, (byte)(id >> 8), (byte)data.Count, (byte)want], ct);
                    switch (code)
                    {
                        case 0 when part.Length > 2:
                            next = part[0] | part[1] << 8;
                            data.AddRange(part.Skip(2));
                            if (data.Count >= 5) size = 5 + data[4];
                            break;
                        // Reservierung abgelaufen oder noch keine da.
                        case 0xC5 or 0xCA or 0xFF or 0xC7 or 0xC8 or 0xC9 when tries < 90 && (code == 0xC5 || want <= 5 || chunk <= 8):
                            if (await card.AskAsync(function, reserve, [], ct, least: 2) is not { } fresh || tries > 5 && data.Count == 0) return (null, Last);
                            hold = fresh[..2];
                            break;
                        // So viel auf einmal gibt diese Karte nicht heraus.
                        case 0xCA or 0xFF or 0xC7 or 0xC8 or 0xC9 when chunk > 8: chunk /= 2; break;
                        default: return (null, Last);
                    }
                }
                return data.Count >= size ? ([.. data.Take(size)], next) : (null, Last);
            }
        }
        m.Missed.Add("Fühler");
        return list;
    }

    private static async Task ProbeAsync(IIpmi card, Machine m, Probe probe, CancellationToken ct)
    {
        if (await card.AskAsync(Sensor, 0x2D, [probe.Number], ct, probe.Lun, least: 2) is { } reading) Judge(m, probe, reading);
    }

    /// <param name="r">Rohwert, Zustand des Fühlers, Schwellen oder Zustände (zwei Bytes).</param>
    internal static void Judge(Machine m, Probe probe, byte[] r)
    {
        // Nicht belegt oder gerade nicht abgefragt.
        if ((r[1] & 0x20) != 0 || (r[1] & 0x40) == 0 || r.Length < 3) return;
        var kind = States.KindOf(probe.Type);
        if (probe.Event == 1)
        {
            if (kind is null || probe.Convert(r[0]) is not { } value) return;
            var bits = r[2] & 0x3F;
            var level = (bits & 0x36) != 0 ? Level.Bad : bits != 0 ? Level.Warn : Level.Ok;
            var low = (bits & 0x07) != 0;
            if (kind == Kinds.Temperature)
            {
                // Zu kalt meldet nur ein Fühler, der nicht belegt ist, und viele Karten zeigen für den 0 Grad.
                if (value == 0 || low && value < 1) return;
                m.Temperature(probe.Name, value, level, $"{Text.N(value)} °C, {(low ? "zu kalt" : "zu heiß")}");
                return;
            }
            if (kind == Kinds.Fan && probe.Percent) m.FanPercent = Math.Max(m.FanPercent ?? 0, value);
            var unit = probe.Percent ? "%" : probe.Units2 switch { 4 => "V", 5 => "A", 6 => "W", 18 => "U/min", _ => "" };
            var shown = $"{Text.N(value)} {unit}".Trim();
            // Den Verbrauch führen viele als Strom oder Spannung.
            if (probe.Units2 == 6 && !probe.Percent) { if (level > Level.Ok) m.Add(Kinds.Voltage, probe.Name, level, $"{shown}, {(low ? "zu niedrig" : "zu hoch")}", shown); return; }
            m.Add(kind, probe.Name, level, kind == Kinds.Fan ? value == 0 ? "steht" : low ? "dreht zu langsam" : "dreht zu schnell" : $"{shown}, {(low ? "zu niedrig" : "zu hoch")}", shown);
            return;
        }
        var states = r[2] | (r.Length > 3 ? r[3] & 0x7F : 0) << 8;
        // Ohne „vorhanden“ sagen die übrigen Zustände eines Netzteils oder Laufwerks nichts.
        var here = probe.Event == 0x6F && probe.Type switch { 0x08 or 0x0D => (states & 1) != 0, 0x0C => (states & 0x40) != 0, 0x07 => (states & 0x80) != 0, _ => false };
        (Level Level, string Text)? worst = null;
        for (var bit = 0; bit < 15; bit++) if ((states & 1 << bit) != 0 && States.Of(probe.Type, probe.Event, bit) is { } found && (worst is null || found.Level > worst.Value.Level)) worst = found;
        if (probe.Event == 0x0B && kind is Kinds.Fan or Kinds.Power) kind = kind == Kinds.Fan ? Kinds.FanSpare : Kinds.PowerSpare;
        if (worst is { } w) m.Add(kind ?? Kinds.Other, kind is Kinds.FanSpare or Kinds.PowerSpare ? "" : probe.Name, w.Level, w.Text);
        else if (here && kind is not null) m.Add(kind, probe.Name);
    }

    // ---- Protokoll ----

    private static async Task LogAsync(IIpmi card, Machine m, List<Probe> probes, CancellationToken ct)
    {
        if (await card.AskAsync(Storage, 0x40, [], ct, least: 3) is not { } info) return;
        var count = info[1] | info[2] << 8;
        if (count == 0) return;
        if (await card.AskAsync(Storage, 0x48, [], ct, least: 4) is { } clock) m.Clock = At(clock, 0);
        async Task<byte[]?> Entry(int id) => await card.AskAsync(Storage, 0x43, [0, 0, (byte)id, (byte)(id >> 8), 0, 0xFF], ct, least: 18);
        var start = 0;
        // Volle Protokolle haben tausende Einträge, die neuesten reichen. Fehlt die errechnete Nummer, beginnt Bastion ein Stück weiter.
        if (count > MostEvents && await Entry(Last) is { } last)
            for (var id = (last[2] | last[3] << 8) - MostEvents; id > 0 && id < (last[2] | last[3] << 8); id += 16) if (await Entry(id) is not null) { start = id; break; }
        List<byte[]> events = [];
        for (var id = start; id != Last && events.Count < 2 * MostEvents;)
        {
            if (await Entry(id) is not { } e) break;
            events.Add(e[2..18]);
            var next = e[0] | e[1] << 8;
            if (next == id) break;
            id = next;
        }
        Events(m, probes, events);
    }

    /// <summary>Zeit der Karte. Kleine Zahlen zählen nur die Sekunden seit ihrem Start.</summary>
    private static DateTime? At(byte[] b, int at) => (uint)(b[at] | b[at + 1] << 8 | b[at + 2] << 16 | b[at + 3] << 24) is var s && s is > 0x20000000 and < uint.MaxValue ? DateTime.UnixEpoch.AddSeconds(s) : null;

    /// <param name="events">Je 16 Bytes, das älteste zuerst.</param>
    internal static void Events(Machine m, List<Probe> probes, List<byte[]> events)
    {
        Dictionary<(byte, byte, int), Incident> open = [];
        foreach (var e in events)
        {
            if (e[2] != 2 || At(e, 3) is not { } at) continue;
            var (type, number, kind, bit) = (e[10], e[11], (byte)(e[12] & 0x7F), e[13] & 0xF);
            // Was wieder in Ordnung kam, ist erledigt.
            if ((e[12] & 0x80) != 0) { open.Remove((number, kind, bit)); continue; }
            if ((kind == 1 ? States.Threshold(type, bit) : States.Of(type, kind, bit)) is not { } state) continue;
            var name = probes.Find(p => p.Number == number)?.Name is { Length: > 0 } known ? known : $"Fühler {number}";
            open[(number, kind, bit)] = new(at, $"{name}: {state.Text}");
        }
        m.Log.AddRange(open.Values);
    }
}
