using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;

namespace Bastion.Server.NetworkDevices;

/// <summary>Letztes vollständiges Ergebnis, wie es am Netzwerkgerät gespeichert ist.</summary>
public sealed record NetworkDeviceData(SnmpSystemDto? System, IReadOnlyList<SnmpInterfaceDto> Interfaces, Tr064Dto? Tr064, DeviceLoadDto? Load = null, IReadOnlyList<TalkerDto>? Talkers = null, SshFacts? Ssh = null)
{
    public static NetworkDeviceData? Parse(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<NetworkDeviceData>(json); }
        catch (JsonException) { return null; }
    }
}

/// <summary>Geschwindigkeit, die ein Gerät nur vorgibt, statt sie zu messen (ab 0.82.2).</summary>
public static class LinkSpeed
{
    private const int Loopback = 24;
    /// <summary>Mehr nennt der alte Weg von net-snmp nie: Er kennt nur 10 und 100 Mbit/s.</summary>
    private const long OldLimit = 100_000_000;

    /// <summary>
    /// Kann das Gerät einen Anschluss nicht fragen, meldet net-snmp unter Linux oft trotzdem 10 oder 100 Mbit/s, etwa für „eth0.1“, während „eth0“ selbst nichts nennt.
    /// Solche Werte werden zu 0 (unbekannt). Sonst stünde Falsches in der Liste, und schnellerer Verkehr fiele als Messfehler weg.
    /// </summary>
    public static IReadOnlyList<SnmpInterfaceDto> WithoutGuesses(IReadOnlyList<SnmpInterfaceDto> list)
    {
        var silent = list.Where(i => i.Speed <= 0).Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        bool Child(SnmpInterfaceDto i) => i.Speed is > 0 and <= OldLimit && i.Name.LastIndexOf('.') is var dot and > 0 && int.TryParse(i.Name.AsSpan(dot + 1), out _) && silent.Contains(i.Name[..dot]);
        // Rät das Gerät bei einem VLAN, dann auch bei abgeschalteten Anschlüssen.
        var guesses = list.Any(Child);
        return list.Select(i => i.Type == Loopback || Child(i) || guesses && !i.Enabled && i.Speed <= OldLimit ? i with { Speed = 0 } : i).ToList();
    }
}

/// <summary>Verkehr einer Schnittstelle in Bit pro Sekunde.</summary>
public readonly record struct TrafficRate(int Index, long In, long Out);

public static class NetworkTraffic
{
    private const int MaxPoints = 360;

    /// <summary>Zeiträume im Diagramm in Tagen, nicht länger als der Verlauf reicht.</summary>
    public static IEnumerable<int> Days(LogRetention retention) => new[] { 1, 7, 30, 90, 365 }.Where(d => d <= retention.Days(LogRetention.Traffic));

    /// <summary>Verkehr einer Schnittstelle als [Zeit in ms, eingehend, ausgehend] in Bit pro Sekunde.</summary>
    /// <param name="read">Zeilen ab dieser Zeit, die älteste zuerst.</param>
    /// <param name="minutes">Abstand zwischen zwei Abfragen.</param>
    public static async Task<object> ChartAsync(LogRetention retention, int index, int hours, int minutes, Func<DateTimeOffset, Task<List<(DateTimeOffset AtUtc, string RatesJson)>>> read)
    {
        hours = Math.Clamp(hours, 1, 24 * retention.Days(LogRetention.Traffic));
        var to = DateTimeOffset.UtcNow;
        var from = to.AddHours(-hours);
        var points = (await read(from)).SelectMany(s => Parse(s.RatesJson).Where(r => r.Index == index).Take(1).Select(r => (s.AtUtc, r.In, r.Out))).ToList();
        // Lange Zeiträume zusammenfassen, feiner kann das Diagramm sie nicht zeigen.
        var step = TimeSpan.FromHours(hours).Ticks / MaxPoints;
        var shown = points.GroupBy(p => p.AtUtc.UtcTicks / step).Select(g => new[] { g.Last().AtUtc.ToUnixTimeMilliseconds(), (long)g.Average(p => p.In), (long)g.Average(p => p.Out) });
        return new { from = from.ToUnixTimeMilliseconds(), to = to.ToUnixTimeMilliseconds(), every = Math.Max(minutes * 60_000L, step / TimeSpan.TicksPerMillisecond), points = shown };
    }

    /// <summary>
    /// Durchschnitt zwischen zwei Abfragen. Nichts, wenn das Gerät dazwischen neu gestartet hat, denn dann beginnen seine Zähler von vorn.
    /// Zähler mit 32 Bit laufen nach 4 GB über, das wird einmal ausgeglichen und verworfen, wenn mehr herauskommt, als die Leitung kann.
    /// </summary>
    public static IReadOnlyList<TrafficRate> Between(NetworkDeviceData? before, NetworkDeviceData now)
    {
        if (before?.System is not { } a || now.System is not { } b) return [];
        var seconds = (b.MeasuredUtc - a.MeasuredUtc).TotalSeconds;
        if (seconds < 1 || b.UptimeSeconds is { } up && a.UptimeSeconds is { } was && up < was) return [];
        var old = before.Interfaces.ToDictionary(i => i.Index);
        var rates = new List<TrafficRate>();
        foreach (var i in now.Interfaces)
        {
            if (!old.TryGetValue(i.Index, out var o) || o.Wide != i.Wide || o.Name != i.Name) continue;
            if (Rate(o.InBytes, i.InBytes, i, seconds) is { } input && Rate(o.OutBytes, i.OutBytes, i, seconds) is { } output) rates.Add(new(i.Index, input, output));
        }
        return rates;
    }

    private static long? Rate(ulong? before, ulong? now, SnmpInterfaceDto i, double seconds)
    {
        if (before is not { } a || now is not { } b) return null;
        double bytes;
        if (b >= a) bytes = b - a;
        else if (!i.Wide) bytes = b + 4294967296.0 - a;
        else return null;
        var bits = bytes * 8 / seconds;
        // Etwas Luft, weil Gerät und Uhr nicht auf die Sekunde genau sind.
        return i.Speed > 0 && bits > i.Speed * 1.2 || bits > long.MaxValue / 2.0 ? null : (long)Math.Round(bits);
    }

    public static string Serialize(IEnumerable<TrafficRate> rates) => JsonSerializer.Serialize(rates.Select(r => new[] { r.Index, r.In, r.Out }));

    public static IReadOnlyList<TrafficRate> Parse(string json)
    {
        try { return (JsonSerializer.Deserialize<List<long[]>>(json) ?? []).Where(r => r.Length == 3).Select(r => new TrafficRate((int)r[0], r[1], r[2])).ToList(); }
        catch (JsonException) { return []; }
    }
}

/// <summary>Status eines Netzwerkgeräts. „Unbekannt“ heißt: Gerade kann niemand nachsehen.</summary>
public static class NetworkDeviceState
{
    public static DeviceState For(NetworkDeviceEntity d, NetworkDeviceLink link)
    {
        if (link.Monitor is null) return Unknown("Nicht geprüft", "Es ist kein Gerät ausgewählt, das dieses hier überwacht.");
        if (!d.Ping && !d.Snmp && !d.Tr064 && !d.Ssh && !d.Rest && !d.Vmware) return Unknown("Nicht geprüft", "Alle Wege, das Gerät abzufragen, sind ausgeschaltet.");
        if (!link.MonitorOnline) return Unknown("Nicht geprüft", $"Das überwachende Gerät „{link.MonitorName}“ ist offline." + (d.LastSeenUtc is { } seen ? $" Letzte Antwort {Time(seen)}" : ""));
        return d.Online switch
        {
            true => new("online", "Online", OfflineLevel.None, d.LastSeenUtc, d.PingMs is { } ms ? $"Ping {NetworkDeviceFormat.Ms(ms)}" : null),
            false => new("offline", "Offline", OfflineLevel.None, d.LastSeenUtc, d.LastSeenUtc is { } last ? $"Letzte Antwort {Time(last)}" : "Hat noch nie geantwortet."),
            _ => Unknown("Nicht geprüft", d.Problem ?? "Die erste Prüfung kommt in der nächsten Minute."),
        };
    }

    private static DeviceState Unknown(string label, string note) => new("unknown", label, OfflineLevel.None, null, note);
    private static string Time(DateTimeOffset t) => t.ToLocalTime().ToString("dd.MM.yyyy, HH:mm");
}
