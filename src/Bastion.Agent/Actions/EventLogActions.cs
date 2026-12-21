using System.Diagnostics.Eventing.Reader;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Windows-Ereignisanzeige: Protokolle auflisten und Ereignisse seitenweise lesen (neueste zuerst).</summary>
[SupportedOSPlatform("windows")]
public static class EventLogActions
{
    public const int MaxPerPage = 500;
    private const int MaxMessageChars = 8000;
    /// <summary>Platz für JSON-Escapes in der SignalR-Antwort lassen: Textbudget deutlich unter dem 256-KB-Limit.</summary>
    private const int Budget = 100_000;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    private static readonly string[] Common = ["Application", "System", "Security", "Setup"];

    public static AgentActionResult ListLogs()
    {
        var names = EventLogSession.GlobalSession.GetLogNames().ToList();
        var result = new List<EventLogInfo>();
        // Die üblichen Protokolle zuerst, dann alle anderen mit Einträgen alphabetisch.
        foreach (var name in Common.Where(c => names.Contains(c, StringComparer.OrdinalIgnoreCase)))
            result.Add(new EventLogInfo(name, Count(name)));
        foreach (var name in names.Where(n => !Common.Contains(n, StringComparer.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase))
        {
            var count = Count(name);
            if (count is null or 0) continue;
            result.Add(new EventLogInfo(name, count));
        }
        return new AgentActionResult(true, $"{result.Count} Protokolle", JsonSerializer.Serialize(result, Json));
    }

    private static long? Count(string name)
    {
        try { return EventLogSession.GlobalSession.GetLogInformation(name, PathType.LogName).RecordCount; }
        catch (Exception) { return null; }
    }

    public static AgentActionResult Query(IReadOnlyDictionary<string, string> args)
    {
        var log = args.GetValueOrDefault("log") ?? "System";
        if (log.Length == 0 || log.Length > 256 || log.IndexOfAny(['"', '\'', '<', '>', '\0']) >= 0)
            return new AgentActionResult(false, "Ungültiger Protokollname.");
        var max = int.TryParse(args.GetValueOrDefault("max"), out var m) ? Math.Clamp(m, 1, MaxPerPage) : 200;
        var search = (args.GetValueOrDefault("search") ?? "").Trim();

        // XPath-Filter aus geprüften Zahlen zusammensetzen (keine freien Texte im Ausdruck).
        var conditions = new List<string>();
        var levels = (args.GetValueOrDefault("levels") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => int.TryParse(l, out var v) ? v : -1).Where(v => v is >= 0 and <= 5).Distinct().ToList();
        if (levels.Count > 0)
        {
            // Level 0 ("Information" bei manchen Quellen) zählt zu 4.
            if (levels.Contains(4) && !levels.Contains(0)) levels.Add(0);
            conditions.Add("(" + string.Join(" or ", levels.Select(l => $"Level={l}")) + ")");
        }
        if (long.TryParse(args.GetValueOrDefault("before"), out var before) && before > 0) conditions.Add($"EventRecordID < {before}");
        if (int.TryParse(args.GetValueOrDefault("eventId"), out var eventId) && eventId >= 0) conditions.Add($"EventID={eventId}");
        var xpath = conditions.Count == 0 ? "*" : $"*[System[{string.Join(" and ", conditions)}]]";

        var query = new EventLogQuery(log, PathType.LogName, xpath) { ReverseDirection = true };
        var entries = new List<EventEntryDto>();
        var size = 0;
        var more = false;
        var scanned = 0;
        using var reader = new EventLogReader(query);
        for (var record = reader.ReadEvent(); record is not null; record = reader.ReadEvent())
        {
            using (record)
            {
                if (entries.Count >= max || size > Budget) { more = true; break; }
                // Bei Suche nicht endlos lesen: nach 20.000 geprüften Einträgen abbrechen.
                if (++scanned > 20_000) { more = true; break; }
                var entry = ToDto(record);
                if (search.Length > 0 && !Matches(entry, search)) continue;
                entries.Add(entry);
                size += entry.Message.Length + entry.Provider.Length + entry.Task.Length + 160;
            }
        }
        var page = new EventPage(log, entries, more);
        return new AgentActionResult(true, $"{entries.Count} Ereignisse", JsonSerializer.Serialize(page, Json));
    }

    private static bool Matches(EventEntryDto e, string search) =>
        e.Message.Contains(search, StringComparison.OrdinalIgnoreCase)
        || e.Provider.Contains(search, StringComparison.OrdinalIgnoreCase)
        || e.EventId.ToString() == search;

    private static EventEntryDto ToDto(EventRecord r)
    {
        string message;
        try { message = r.FormatDescription() ?? ""; }
        catch (Exception) { message = ""; }
        if (message.Length == 0)
        {
            // Ohne Meldungstext (Quelle nicht installiert): Eigenschaften anzeigen wie die Ereignisanzeige.
            var sb = new StringBuilder("Die Beschreibung für das Ereignis wurde nicht gefunden. Daten:");
            try { foreach (var p in r.Properties) sb.Append("\n").Append(p.Value); } catch (Exception) { }
            message = sb.ToString();
        }
        if (message.Length > MaxMessageChars) message = message[..MaxMessageChars] + " …";
        string task = "", levelName = "", user = "";
        try { task = r.TaskDisplayName ?? ""; } catch (Exception) { }
        try { levelName = r.LevelDisplayName ?? ""; } catch (Exception) { }
        try
        {
            if (r.UserId is { } sid)
                user = sid.IsValidTargetType(typeof(System.Security.Principal.NTAccount))
                    ? sid.Translate(typeof(System.Security.Principal.NTAccount)).Value : sid.Value;
        }
        catch (Exception) { user = r.UserId?.Value ?? ""; }
        var level = r.Level ?? 4;
        if (levelName.Length == 0) levelName = LevelName(level);
        return new EventEntryDto(r.RecordId ?? 0, r.TimeCreated is { } t ? new DateTimeOffset(t.ToUniversalTime(), TimeSpan.Zero) : null,
            level, levelName, r.ProviderName ?? "", r.Id, task, user, message);
    }

    public static string LevelName(int level) => level switch
    {
        1 => "Kritisch", 2 => "Fehler", 3 => "Warnung", 5 => "Ausführlich", _ => "Informationen",
    };
}
