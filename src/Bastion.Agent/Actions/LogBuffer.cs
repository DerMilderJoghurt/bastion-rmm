using System.Collections.Concurrent;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Log des Agents für „Agent-Log abrufen“. Die Einträge stehen in einer Datei (ab 0.72.0, <see cref="LogFile"/>), die letzten zusätzlich im Speicher,
/// falls sie sich nicht schreiben lässt.
/// </summary>
public sealed class LogBuffer(LogFile? file = null)
{
    /// <summary>So viele Zeilen gehen höchstens an den Server.</summary>
    public const int MaxLines = 10_000;
    public const int Capacity = 300;
    private readonly ConcurrentQueue<string> _lines = new();

    public void Add(string line)
    {
        line = LogSecrets.Mask(line);
        file?.Add(line);
        _lines.Enqueue(line);
        while (_lines.Count > Capacity && _lines.TryDequeue(out _)) { }
    }

    /// <param name="level">Nur ab dieser Schwere, siehe <see cref="AgentLogLevels"/>.</param>
    public IReadOnlyList<string> Tail(int count, string? level = null)
    {
        bool Keep(string line) => AgentLogLevels.Includes(level, line);
        if (file?.Tail(count, Keep) is { Count: > 0 } stored) return stored;
        return _lines.Where(Keep).TakeLast(count).ToList();
    }

    /// <inheritdoc cref="LogFile.Page"/>
    public AgentLogPage Page(int count, string? level, string? search, string? cursor, int maxChars)
    {
        bool Keep(string line) => AgentLogLevels.Includes(level, line);
        var page = file?.Page(count, Keep, search, cursor, maxChars);
        // Ohne Datei bleibt nur, was im Speicher steht.
        return page is { Lines.Count: 0, Cursor: null } or null && string.IsNullOrEmpty(cursor)
            ? new AgentLogPage(_lines.Where(Keep).Where(l => string.IsNullOrEmpty(search) || l.Contains(search, StringComparison.OrdinalIgnoreCase)).TakeLast(count).ToList(), null) : page ?? new AgentLogPage([], null);
    }

    /// <inheritdoc cref="LogFile.Next"/>
    public (string To, byte[] Text)? Next(string? position, int max) => file?.Next(position, max);

    private int _urgent;
    /// <summary>Seit dem letzten Mal kam eine Warnung oder ein Fehler dazu. Die soll der Server bald haben.</summary>
    public bool IsUrgent => Volatile.Read(ref _urgent) == 1;
    public void TakeUrgent() => Volatile.Write(ref _urgent, 0);

    // ---- Wiederkehrende Warnungen und Fehler für die Geräteseite ----
    /// <summary>So lange gilt ein Fehler ohne neues Vorkommen noch als aktuell. Klappt der Vorgang wieder, ist er sofort erledigt.</summary>
    public static readonly TimeSpan ProblemWindow = AgentProblemDto.CurrentFor;
    /// <summary>Ab so vielen Vorkommen im Fenster gilt eine Meldung als wiederkehrend.</summary>
    public const int ProblemThreshold = 3;
    /// <summary>Das Inventar läuft nur in großen Abständen und fängt jedes Mal neu an: Hier zählt schon ein Fehler.</summary>
    private static int ThresholdFor(string source) => source == "InventoryCollector" ? 1 : ProblemThreshold;
    private const int MaxProblemKeys = 200;
    private readonly Lock _problemLock = new();
    private readonly Dictionary<string, Problem> _problems = new(StringComparer.Ordinal);

    private sealed class Problem(string level, string source, string? subject)
    {
        public string Level = level;
        public readonly string Source = source;
        public readonly string? Subject = subject;
        public string Message = "";
        public readonly Queue<DateTimeOffset> Times = new();
    }

    /// <summary>Merkt sich eine Warnung oder einen Fehler. <paramref name="key"/> fasst gleiche Meldungen zusammen (Vorlage ohne Werte), <paramref name="subject"/> nennt den Vorgang.</summary>
    public void Track(string level, string source, string key, string message, DateTimeOffset? at = null, string? subject = null)
    {
        var now = at ?? DateTimeOffset.UtcNow;
        Volatile.Write(ref _urgent, 1);
        lock (_problemLock)
        {
            var id = source + "|" + subject + "|" + key;
            if (!_problems.TryGetValue(id, out var p))
            {
                if (_problems.Count >= MaxProblemKeys) Prune(now);
                if (_problems.Count >= MaxProblemKeys) return;
                _problems[id] = p = new Problem(level, source, subject);
            }
            if (level == "ERROR" || level == "CRIT") p.Level = level;
            p.Message = message.Length > 300 ? message[..300] + " …" : message;
            p.Times.Enqueue(now);
            while (p.Times.Count > 1000) p.Times.Dequeue();
        }
    }

    /// <summary>Der Vorgang hat geklappt: Seine früheren Fehler sind erledigt (ab 0.48.0). Im Log bleiben sie stehen.</summary>
    /// <param name="subject">null = alles aus dieser Quelle.</param>
    public void Resolve(string source, string? subject = null)
    {
        lock (_problemLock)
            foreach (var id in _problems.Where(p => p.Value.Source == source && (subject is null || p.Value.Subject == subject)).Select(p => p.Key).ToList())
                _problems.Remove(id);
    }

    /// <summary>
    /// Jemand hat ein Inventar angefordert (ab 0.88.1): Vorbei ist damit alles, was dabei nicht wieder auftritt. Ein Update, das bis jetzt nicht
    /// geklappt hat, bleibt stehen (danach liefe ein neuer Agent mit leerem Gedächtnis), ebenso nicht gespeicherte Zugangsdaten.
    /// </summary>
    public void Settle()
    {
        lock (_problemLock)
            foreach (var id in _problems.Where(p => p.Value.Source is not ("AgentUpdater" or "AgentStateStore")).Select(p => p.Key).ToList())
                _problems.Remove(id);
    }

    /// <summary>Meldungen, die im Beobachtungsfenster mindestens <see cref="ProblemThreshold"/>-mal vorkamen, häufigste zuerst.</summary>
    public IReadOnlyList<AgentProblemDto> RecurringProblems(DateTimeOffset? at = null)
    {
        var now = at ?? DateTimeOffset.UtcNow;
        lock (_problemLock)
        {
            Prune(now);
            return _problems.Values.Where(p => p.Times.Count >= ThresholdFor(p.Source))
                .OrderByDescending(p => p.Times.Count)
                .Take(10)
                .Select(p => new AgentProblemDto(p.Level.Trim(), p.Source, p.Message, p.Times.Count, p.Times.Last()))
                .ToList();
        }
    }

    private void Prune(DateTimeOffset now)
    {
        foreach (var (id, p) in _problems.ToList())
        {
            while (p.Times.Count > 0 && now - p.Times.Peek() > ProblemWindow) p.Times.Dequeue();
            if (p.Times.Count == 0) _problems.Remove(id);
        }
    }
}

[ProviderAlias("Buffer")]
public sealed class LogBufferProvider(LogBuffer buffer) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new BufferLogger(buffer, ShortName(categoryName), categoryName.StartsWith("Bastion", StringComparison.Ordinal), categoryName.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
    public void Dispose() { }

    private static string ShortName(string category)
    {
        var dot = category.LastIndexOf('.');
        return dot >= 0 ? category[(dot + 1)..] : category;
    }

    /// <summary>Text der Ausnahme. Meldungen von Windows (COM, WMI) sind manchmal leer, dann bleibt wenigstens der Fehlercode.</summary>
    internal static string Reason(Exception ex)
    {
        var text = ex.Message.Trim();
        if (text.Length > 0 && ex is not System.Runtime.InteropServices.COMException) return text;
        var code = $"0x{ex.HResult:X8}";
        if (text.Length == 0 && OperatingSystem.IsWindows()) text = new System.ComponentModel.Win32Exception(ex.HResult).Message.Trim();
        return text.Length == 0 ? code : text.Contains(code, StringComparison.OrdinalIgnoreCase) ? text : $"{text} ({code})";
    }

    /// <param name="own">Vom Agent selbst.</param>
    /// <param name="quiet">Die Verbindung zum Server (SignalR) schreibt nur im ausführlichen Log Einzelheiten.</param>
    private sealed class BufferLogger(LogBuffer buffer, string category, bool own, bool quiet) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel < LogLevel.None && (VerboseLog.On ? own || logLevel >= LogLevel.Debug : logLevel >= (own ? LogLevel.Debug : quiet ? LogLevel.Warning : LogLevel.Information));

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var level = logLevel switch
            {
                LogLevel.Trace => "TRACE",
                LogLevel.Debug => "DEBUG",
                LogLevel.Information => "INFO ",
                LogLevel.Warning => "WARN ",
                LogLevel.Error => "ERROR",
                LogLevel.Critical => "CRIT ",
                _ => "     ",
            };
            var message = formatter(state, exception);
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {category}: {message}";
            if (exception is not null) line += $" | {exception.GetType().Name}: {Reason(exception)}";
            buffer.Add(line);
            if (logLevel >= LogLevel.Warning)
            {
                // Gleiche Meldung mit anderen Werten zählt als dieselbe: Vorlage aus dem strukturierten Log nehmen.
                var values = state as IReadOnlyList<KeyValuePair<string, object?>>;
                var key = values?.FirstOrDefault(v => v.Key == "{OriginalFormat}").Value as string ?? message;
                // Woran es lag (Auftrag, Zusatzprogramm …), damit ein Erfolg nur den eigenen Fehler erledigt.
                var subject = values?.FirstOrDefault(v => v.Key is "Kind" or "Op" or "Name").Value?.ToString();
                if (exception is not null) key += "|" + exception.GetType().Name;
                buffer.Track(level.Trim(), category, key, exception is null ? message : $"{message} ({Reason(exception)})", subject: subject);
            }
        }
    }
}
