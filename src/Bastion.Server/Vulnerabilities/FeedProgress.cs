namespace Bastion.Server.Vulnerabilities;

/// <summary>Was mit einer Quelle gerade geschieht, für die Spalte „Status“.</summary>
/// <param name="Kind">wait, busy, pause, ok, bad oder idle.</param>
/// <param name="Percent">null = nicht bekannt.</param>
/// <param name="Detail">Teil der Quelle, z. B. „NVD 2019 (8 von 26)“.</param>
public sealed record FeedStatus(string Kind, string Text, int? Percent = null, string? Detail = null)
{
    public string Badge => Kind switch { "busy" => "info", "pause" or "wait" => "warn", "ok" => "ok", "bad" => "bad", _ => "outline" };
    /// <summary>Ohne Zahlen, für den Filter der Spalte.</summary>
    public string Word => Kind switch { "busy" => "Lädt", "pause" => "Quelle lehnt ab", _ => Text };
}

/// <summary>
/// Laufender Stand beim Laden der CVE-Quellen (ab 0.80.0). Er entsteht dort, wo geladen wird, gilt also auch für Läufe im Hintergrund.
/// Geladen wird immer nur eine Datei zur Zeit. Nach dem Lauf bleibt stehen, wie es für jede Quelle ausging.
/// </summary>
public sealed class FeedProgress
{
    private enum Part { Waiting, Running, Done, Failed }

    private readonly Lock _lock = new();
    private readonly List<(string Key, Part Part)> _round = [];
    private string? _phase, _detail;
    private long _done, _total;
    private int? _percent;
    private DateTimeOffset? _until;

    /// <summary>Quelle, unter der ein Abruf in der Liste steht. Jahrgänge der NVD, Monate von Microsoft und die drei Abrufe der EUVD sind je eine Quelle.</summary>
    public static string Group(string key) => key.Split(':')[0] switch { "nvd" => "NVD", "msrc" => "Microsoft", VulnFeeds.Euvd => VulnFeeds.Label(VulnFeeds.Euvd), _ => VulnFeeds.Label(key) };

    /// <summary>Ein Lauf beginnt mit diesen Abrufen, in dieser Reihenfolge.</summary>
    internal void Begin(IEnumerable<string> keys)
    {
        lock (_lock)
        {
            _round.Clear();
            _round.AddRange(keys.Select(k => (k, Part.Waiting)));
            Reset();
        }
    }

    internal void Start(string key)
    {
        lock (_lock)
        {
            Set(key, Part.Running, add: true);
            Reset();
            _phase = "Verbindet";
            _detail = key switch { VulnFeeds.EuvdExploited => "Ausgenutzte Lücken", VulnFeeds.EuvdIds => "Kennungen", VulnFeeds.Euvd => "Änderungen", _ => null };
        }
    }

    internal void Finish(string key, bool ok) { lock (_lock) { Set(key, ok ? Part.Done : Part.Failed); Reset(); } }

    /// <summary>War doch nicht dran.</summary>
    internal void Skip(string key) { lock (_lock) _round.RemoveAll(r => r.Key == key && r.Part == Part.Waiting); }

    /// <summary>Was jetzt noch wartet, kommt in diesem Lauf nicht mehr dran.</summary>
    internal void End() { lock (_lock) { _round.RemoveAll(r => r.Part is Part.Waiting or Part.Running); Reset(); } }

    /// <param name="total">Größe in Bytes, null oder 0 = nicht bekannt.</param>
    internal void Phase(string text, long? total) { lock (_lock) (_phase, _done, _total, _until) = (text, 0, total ?? 0, null); }
    internal void Load(long? total) => Phase("Lädt herunter", total);
    internal void Read(long? total) => Phase("Wird eingelesen", total);
    internal void Add(long bytes) { lock (_lock) _done += bytes; }

    /// <summary>Besteht eine Quelle aus vielen kleinen Abfragen, zählt der Weg durch alle.</summary>
    internal void Step(string detail, int percent) { lock (_lock) (_detail, _percent, _until) = (detail, Math.Clamp(percent, 0, 99), null); }

    /// <summary>Die Quelle hat abgelehnt, weiter geht es erst später.</summary>
    internal void Pause(DateTimeOffset until) { lock (_lock) _until = until; }

    private void Reset() => (_phase, _detail, _done, _total, _percent, _until) = (null, null, 0, 0, null, null);

    private void Set(string key, Part part, bool add = false)
    {
        var at = _round.FindIndex(r => r.Key == key);
        if (at >= 0) _round[at] = (key, part); else if (add) _round.Add((key, part));
    }

    /// <summary>Quellen, die in diesem Lauf vorkommen, auch wenn es von ihnen noch keine Daten gibt.</summary>
    public IReadOnlyList<string> Groups { get { lock (_lock) return [.. _round.Select(r => Group(r.Key)).Distinct()]; } }

    /// <param name="failed">Letzter bekannter Ausgang, falls die Quelle seit dem Start nicht dran war.</param>
    /// <param name="loaded">Gibt es schon Daten?</param>
    public FeedStatus Of(string group, bool failed, bool loaded)
    {
        lock (_lock)
        {
            var parts = _round.Where(r => Group(r.Key) == group).ToList();
            if (parts.FindIndex(p => p.Part == Part.Running) is >= 0 and var at)
            {
                var name = _detail ?? (parts.Count > 1 ? VulnFeeds.Label(parts[at].Key) : null);
                var detail = parts.Count > 1 ? $"{name} ({at + 1} von {parts.Count})" : name;
                if (_until is { } until) return new("pause", $"Quelle lehnt ab, weiter um {until.ToLocalTime():HH:mm}", _percent, detail);
                // Am Ende einer Datei schreibt noch die Datenbank, „100 %“ stünde dann zu früh da.
                var percent = _percent ?? (_total > 0 && _done * 100 / _total is < 99 and var p ? (int)p : null);
                var size = percent is null && _total == 0 && _done > 0 ? $", {_done / 1048576d:0.0} MB".Replace('.', ',') : "";
                return new("busy", (_phase ?? "Verbindet") + (percent is { } n ? $" {n} %" : size), percent, detail);
            }
            if (parts.Any(p => p.Part == Part.Waiting)) return new("wait", "Wartet");
            if (parts.Count > 0) failed = parts.Any(p => p.Part == Part.Failed);
            return failed ? new("bad", "Fehler") : loaded || parts.Count > 0 ? new("ok", "Fertig") : new("idle", "Noch nicht geladen");
        }
    }
}
