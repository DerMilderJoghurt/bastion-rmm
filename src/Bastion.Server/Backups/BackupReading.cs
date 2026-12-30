using System.Globalization;
using System.Text.Json.Serialization;
using Bastion.Server.Agents;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Backups;

/// <summary>Ein Balken im Verlauf.</summary>
/// <param name="Why">Ursache in einem Satz, sonst die Meldung des Programms.</param>
public sealed record BackupMark(long Start, string Tone, string? Why, string? Duration, long? Size, string? Mode);

/// <summary>Ein Gast oder Rechner mit seiner Kennung im Programm.</summary>
public sealed record BackupMachine(string Id, string Name);

/// <summary>Das Gerät, auf dem ein Auftrag startet, wenn es ein anderes ist: Proxmox VE sichert auf einen Proxmox Backup Server.</summary>
public sealed record BackupHost(Guid Id, string Name, bool Online);

/// <summary>Ein Sicherungsauftrag, wie ihn der Agent gemeldet hat, ergänzt um das, was erst aus dem Verlauf folgt (ab 0.102.0).</summary>
/// <param name="Kind">Art des Auftrags als Text. In der Ausgabe „category“, denn „kind“ bleibt überall unübersetzt.</param>
/// <param name="State">bad, old, warn, new, run, ok, off oder unknown, siehe <see cref="BackupReading.State"/>.</param>
/// <param name="Good">Ende des letzten Laufs, der eine Sicherung hinterlassen hat.</param>
/// <param name="Usual">Üblicher Abstand zwischen zwei Läufen in Millisekunden.</param>
/// <param name="Marks">Die letzten 14 Läufe, der neueste zuletzt.</param>
/// <param name="On">Startet auf diesem Gerät, null = auf dem eigenen.</param>
public sealed record BackupJob([property: AsIs] string Title, string Product, [property: JsonPropertyName("category")] string? Kind, string State, string? Id, string? Type, [property: AsIs] string Modes, [property: AsIs] string Stops, string? Locked,
    bool Running, long? Percent, long? Begun, long? Last, string? Duration, long? Size, string? Mode, long? Next, string? Plan, [property: AsIs] string? Target, string? Why, string? Note, string? Version, string? About, string? Fault,
    IReadOnlyList<BackupMachine> Failed, IReadOnlyList<BackupMark> Marks, long? Good, long? Usual, BackupHost? On = null)
{
    [JsonIgnore] public string? Result { get; init; }
    [JsonIgnore] public IReadOnlyList<string> Guests { get; init; } = [];
    [JsonIgnore] public string? Store { get; init; }
    /// <summary>Beginn, Ergebnis und Grund aller Läufe der letzten zwei Wochen, für den Balken je Tag.</summary>
    [JsonIgnore] public IReadOnlyList<BackupMark> Recent { get; init; } = [];

    /// <summary>Aufräumen, Prüfen und Abgleichen legen selbst keine neue Sicherung an.</summary>
    [JsonIgnore] public bool IsTask => Type is BackupAreas.Prune or BackupAreas.Verify or BackupAreas.Collect or BackupAreas.Sync;
    [JsonIgnore] public bool IsManual => Type == BackupAreas.Manual;
}

/// <summary>Letzte gute Sicherung einer Maschine.</summary>
/// <param name="Good">Null = kommt nur in fehlgeschlagenen Läufen vor.</param>
/// <param name="Usual">Üblicher Abstand in Millisekunden, null bei nur einer Sicherung.</param>
public sealed record BackupSeen(long? Good, long? Usual, string Product, string? Title);

/// <summary>Alles, was Bastion über die Sicherungen eines Geräts weiß.</summary>
/// <param name="Machines">Namen aller Rechner und Gäste, die in den letzten Läufen vorkamen, klein und ohne Domäne.</param>
public sealed record BackupState(IReadOnlyList<BackupJob> Jobs, IReadOnlySet<string> Machines)
{
    /// <summary>Wann jede Maschine zuletzt gut gesichert wurde. Schlüssel ist der Name wie in <see cref="Machines"/>, bei Proxmox VE dazu „#103“.</summary>
    [JsonIgnore] public IReadOnlyDictionary<string, BackupSeen> Seen { get; init; } = new Dictionary<string, BackupSeen>();
    /// <summary>Mindestens ein Lauf hat mehr Maschinen, als der Agent aufzählt.</summary>
    [JsonIgnore] public bool Cut { get; init; }

    public static readonly BackupState None = new([], new HashSet<string>());
}

/// <summary>Liest die gespeicherten Bereiche <see cref="BackupAreas.Jobs"/> und <see cref="BackupAreas.Runs"/>.</summary>
public static class BackupReading
{
    public const int Marks = 14;
    private const long Day = 86_400_000;
    /// <summary>So lange zählt ein Rechner als gesichert, nachdem er zuletzt in einem Lauf vorkam.</summary>
    private const long MachineDays = 35 * Day;
    /// <summary>Früher ist keine Sicherung „zu alt“, auch wenn sie sonst stündlich läuft.</summary>
    private const long Patience = 2 * Day;

    private static string? Text(Dictionary<string, object> row, string key) => row.GetValueOrDefault(key) switch { string s when s.Length > 0 => s, null or "" => null, IFormattable f => f.ToString(null, CultureInfo.InvariantCulture), var o => o.ToString() };
    private static long? Number(Dictionary<string, object> row, string key) => row.GetValueOrDefault(key) switch { long n => n, double d => (long)d, _ => null };

    /// <summary>Ergebnis eines Laufs als Farbe. „Unbekannt“ steht mit „info“ im Verlauf.</summary>
    private static string Tone(Dictionary<string, object> run) => Text(run, "tone") is ("ok" or "warn" or "bad") and var tone ? tone : "info";

    public static BackupState Read(string? jobs, string? runs, DateTimeOffset now)
    {
        var (at, all) = (now.ToUnixTimeMilliseconds(), AreaRows.Read(runs).Where(r => Number(r, "start") is not null).ToList());
        var byProduct = all.ToLookup(r => Text(r, "product"));
        var machines = new HashSet<string>(StringComparer.Ordinal);
        foreach (var run in all.Where(r => at - Number(r, "start") < MachineDays))
            foreach (var line in Text(run, BackupAreas.Objects)?.Split('\n') ?? [])
                if (Plain(line.Split('\t')[0]) is { Length: > 0 } name) machines.Add(name);
        return new([.. AreaRows.Read(jobs).Select(j => Job(j, [.. byProduct[Text(j, "product")].Where(r => BackupRuns.Same(j, r)).OrderByDescending(r => Number(r, "start"))], at))], machines)
        {
            Seen = SeenIn(all), Cut = all.Any(r => at - Number(r, "start") < MachineDays && Text(r, BackupAreas.Objects) is { Length: > CutFrom }),
        };
    }

    /// <summary>Der Agent kürzt die Liste der Maschinen eines Laufs bei 3.900 Zeichen.</summary>
    private const int CutFrom = 3600;

    private static Dictionary<string, BackupSeen> SeenIn(IEnumerable<Dictionary<string, object>> runs)
    {
        var found = new Dictionary<string, List<(long At, bool Good, string Product, string? Title)>>(StringComparer.Ordinal);
        foreach (var run in runs)
        {
            var (tone, product, end) = (Tone(run), Text(run, "product") ?? "", Number(run, "end") ?? Number(run, "start")!.Value);
            foreach (var line in Text(run, BackupAreas.Objects)?.Split('\n') ?? [])
            {
                var parts = line.Split('\t');
                var result = parts.Length > 1 && parts[1].Length > 0 ? parts[1] : tone;
                var keys = new[] { Plain(parts[0]), product == BackupAreas.ProxmoxVe ? Number(parts[0]) : null };
                foreach (var key in keys) if (key is { Length: > 0 }) (found.TryGetValue(key, out var list) ? list : found[key] = []).Add((end, result is "ok" or "warn", product, Text(run, "title")));
            }
        }
        return found.ToDictionary(f => f.Key, f =>
        {
            var good = f.Value.Where(r => r.Good).OrderByDescending(r => r.At).ToList();
            var gaps = good.Zip(good.Skip(1), (a, b) => a.At - b.At).Where(d => d > 0).Order().ToList();
            var last = good.Count > 0 ? good[0] : f.Value.MaxBy(r => r.At);
            return new BackupSeen(good.Count > 0 ? good[0].At : null, gaps.Count == 0 ? null : gaps[gaps.Count / 2], last.Product, last.Title);
        }, StringComparer.Ordinal);
    }

    /// <summary>„DO-EX-01 (VM 103)“ → „#103“.</summary>
    private static string? Number(string name)
        => name.TrimEnd() is var t && t.EndsWith(')') && t.LastIndexOf(' ') is > 0 and var cut && t[(cut + 1)..^1] is { Length: > 0 } id && id.All(char.IsAsciiDigit) ? "#" + id : null;

    /// <summary>„DO-EX-01.firma.example (VM 103)“ → „do-ex-01“, so lassen sich Rechner mit Geräten vergleichen.</summary>
    internal static string Plain(string name)
    {
        var text = name.Trim();
        if (text.EndsWith(')') && text.LastIndexOf(" (", StringComparison.Ordinal) is > 0 and var cut) text = text[..cut];
        // Eine IP-Adresse behält ihre Punkte.
        if (!System.Net.IPAddress.TryParse(text, out _) && text.IndexOf('.') is > 0 and var dot) text = text[..dot];
        return text.ToLowerInvariant();
    }

    private static BackupMark Mark(Dictionary<string, object> r)
    {
        var (tone, note) = (Tone(r), Text(r, "note"));
        return new(Number(r, "start")!.Value, tone, BackupAdvice.For(note, tone, Text(r, "target"))?.Cause ?? note, Text(r, "duration"), Number(r, "size"), Text(r, "mode"));
    }

    private static BackupJob Job(Dictionary<string, object> j, List<Dictionary<string, object>> runs, long now)
    {
        string? Of(string key) => Text(j, key);
        var (fault, result, note, last, target) = (Of("fault"), Of("result"), Of("note"), Number(j, "last"), Of("target"));
        // Bis 0.101.0 meldete der Agent eine gescheiterte Abfrage nur im Text.
        if (fault is null && Of("state") == "Nicht lesbar") fault = BackupAreas.FaultOther;
        var good = runs.FirstOrDefault(r => Tone(r) is "ok" or "warn") is { } g ? Number(g, "end") ?? Number(g, "start") : null;
        // Acronis und NAKIVO nennen nur das letzte Ergebnis, keinen Verlauf.
        if (result is "ok" or "warn" && last > (good ?? 0)) good = last;
        var starts = runs.Select(r => Number(r, "start")!.Value).Take(20).ToList();
        var gaps = starts.Zip(starts.Skip(1), (a, b) => a - b).Where(d => d > 0).Order().ToList();
        var running = Number(j, "running") == 1;
        var help = running ? null : BackupAdvice.For(note, result, target);
        var recent = runs.TakeWhile(r => now - Number(r, "start") < 15 * Day).Select(Mark).ToList();
        return new(Of("title") ?? "Ohne Namen", Of("product") ?? "", Of("kind"), "", Of("id"), Of("type"), Of("modes") ?? "", Of("stops") ?? "", Of("locked"), running, Number(j, "percent"), Number(j, "begun"), last, Of("duration"), Number(j, "size"), Of("mode"),
            Number(j, "next"), Of("plan"), target, fault is null ? help?.Cause ?? note : BackupAdvice.ForFault(fault, Of("product") ?? "").Cause, note, Of("version"), Of("about"), fault,
            [.. (Of("failed") ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).Select(p => new BackupMachine(p[0], p.Length > 1 && p[1].Length > 0 ? p[1] : p[0]))],
            [.. runs.Take(Marks).Select(Mark).Reverse()], good, gaps.Count == 0 ? null : gaps[gaps.Count / 2])
        {
            Result = result, Store = Of("store"), Recent = recent, Guests = (Of("guests") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries),
        };
    }

    /// <summary>
    /// Zustand eines Auftrags. „old“ gilt, wenn die letzte gute Sicherung älter ist als zwei Tage und als das Zweieinhalbfache des üblichen Abstands:
    /// So fällt ein Server auf, der seit Tagen aus ist, ein Monatsband dagegen nicht.
    /// </summary>
    public static string State(BackupJob j, long now) => j switch
    {
        { Fault: not null } => "bad",
        { Running: true } => "run",
        { Plan: { } plan } when plan.Contains("ausgeschaltet", StringComparison.Ordinal) && !j.IsTask => "off",
        { Result: "bad" } => "bad",
        _ when IsOld(j, now) => "old",
        { Result: "warn" } => "warn",
        { Result: "ok" } => "ok",
        { Last: null } => "new",
        _ => "unknown",
    };

    internal static bool IsOld(BackupJob j, long now)
        => !j.IsTask && !j.IsManual && j.Good is { } good && now - good > Math.Max(Patience, (long)(2.5 * (j.Usual ?? 0)));

    public static BackupJob At(BackupJob j, long now) => j with { State = State(j, now) };

    private static readonly string[] Order = ["bad", "old", "warn", "new", "run", "unknown", "ok", "off"];
    public static int Rank(string state) => Array.IndexOf(Order, state) is >= 0 and var i ? i : Order.Length;

    /// <summary>Schlimmster Lauf je Tag, der heutige Tag zuletzt. Ohne Lauf bleibt der Tag leer.</summary>
    public static IReadOnlyList<BackupMark?> Days(IEnumerable<BackupJob> jobs, long now)
    {
        var days = new BackupMark?[Marks];
        foreach (var j in jobs)
        {
            foreach (var m in j.Recent) if ((now - m.Start) / Day is >= 0 and < Marks and var back) Put(Marks - 1 - (int)back, m);
            if (j.Running) Put(Marks - 1, new(j.Begun ?? now, "run", null, null, null, null));
        }
        return days;
        void Put(int i, BackupMark m) { if (days[i] is not { } old || Rank(m.Tone) < Rank(old.Tone)) days[i] = m; }
    }

    /// <summary>„Veeam Backup &amp; Replication 13“, „Proxmox VE 9.1“.</summary>
    public static string Program(string product, string? version)
    {
        var parts = version?.Split('.', '-') ?? [];
        return parts.Length == 0 || !int.TryParse(parts[0], out _) ? product : parts.Length > 1 && parts[1] is not ("0" or "") && int.TryParse(parts[1], out _) ? $"{product} {parts[0]}.{parts[1]}" : $"{product} {parts[0]}";
    }
}

/// <summary>Eine Zeile unter „Letzte Läufe“.</summary>
/// <param name="Title">Name, unter dem der Lauf gespeichert ist. Damit holt die Seite seine Einzelheiten.</param>
/// <param name="Job">Auftrag, zu dem er gehört, falls das ein anderer Name ist.</param>
/// <param name="Id">Kennung des Auftrags am Gerät. Zwei Aufträge können gleich heißen.</param>
/// <param name="Owner">Gerät und Kennung des Auftrags in <paramref name="Job"/>.</param>
/// <param name="More">Es gibt Maschinen oder ein Protokoll dazu.</param>
public sealed record BackupRunRow([property: AsIs] string Title, [property: AsIs] string? Job, [property: AsIs] string? Id, [property: AsIs] string? Owner, string Product, long Start, long? End, string Tone, string State, string? Mode, string? Duration, long? Size, string? Why, string? Note,
    [property: AsIs] string? Target, string? Version, long? Processed, long? Read, long? Sent, double? Speed, string? Neck, bool More);

public static class BackupRuns
{
    private static string? Text(Dictionary<string, object> row, string key) => row.GetValueOrDefault(key) is string { Length: > 0 } s ? s : null;
    private static long? Number(Dictionary<string, object> row, string key) => row.GetValueOrDefault(key) switch { long n => n, double d => (long)d, _ => null };

    /// <summary>
    /// Gehört der Lauf zu diesem Auftrag? Sonst entscheidet der Name. Bei Proxmox heißen zwei verschiedene Aufträge aber leicht gleich, zum Beispiel „VM 100“ von zwei Servern
    /// in zwei Datenspeichern, dort zählt die Kennung. Läufe von früher haben keine, bei ihnen muss das Ziel passen.
    /// </summary>
    public static bool Same(Dictionary<string, object> job, Dictionary<string, object> run)
    {
        if (Text(job, "product") != Text(run, "product")) return false;
        if (!Strict(Text(job, "product"))) return Text(job, "title") == Text(run, "title");
        if (Text(job, "id") is { } a && Text(run, "id") is { } b) return a == b;
        return Text(job, "title") == Text(run, "title") && (Text(job, "target") is not { } to || Text(run, "target") is not { } at || to == at);
    }
    internal static bool Strict(string? product) => product is BackupAreas.ProxmoxVe or BackupAreas.ProxmoxBackup;

    /// <summary>Store eines Auftrags von Proxmox VE: Server|Datenspeicher|Namensraum.</summary>
    private static (string, string) Space(string? store) => store?.Split('|') is { Length: > 1 } p ? (p[1], p.Length > 2 ? p[2] : "") : ("", "");

    /// <param name="jobs">Aufträge des Geräts. Am Proxmox Backup Server kommt jeder Gast einzeln an, der Auftrag dazu steht am Proxmox VE.</param>
    public static IEnumerable<BackupRunRow> Of(string? runs, IReadOnlyList<BackupJob> jobs)
    {
        var sent = jobs.Where(j => j.On is not null).ToList();
        return AreaRows.Read(runs).Where(r => Number(r, "start") is not null).Select(r =>
        {
            var (note, tone, target, title) = (Text(r, "note"), Text(r, "tone") ?? "", Text(r, "target"), Text(r, "title") ?? "");
            var id = Text(r, "id");
            // guest:<Datenspeicher>:<Namensraum>:vm/100
            var parts = sent.Count > 0 && Text(r, "product") == BackupAreas.ProxmoxBackup && id is not null && id.StartsWith(BackupAreas.Guest + ":", StringComparison.Ordinal) ? id.Split(':') : [];
            var owners = parts.Length < 4 ? [] : sent.Where(j => Space(j.Store) == (parts[1], string.Join(':', parts[2..^1])) && j.Guests.Contains(parts[^1][(parts[^1].IndexOf('/') + 1)..])).ToList();
            var owner = owners.Count == 1 ? owners[0] : null;
            return new BackupRunRow(title, owner?.Title, id, owner is null ? null : $"{owner.On!.Id}:{owner.Id}", Text(r, "product") ?? "", Number(r, "start")!.Value, Number(r, "end"), tone, Text(r, "state") ?? "", Text(r, "mode"), Text(r, "duration"), Number(r, "size"), BackupAdvice.For(note, tone, target)?.Cause ?? note, note, target,
                Text(r, "version"), Number(r, "processed"), Number(r, "read"), Number(r, "sent"), Number(r, "speed"), Text(r, "neck"), r.ContainsKey(BackupAreas.Objects) || r.ContainsKey(BackupAreas.Log));
        });
    }
}
