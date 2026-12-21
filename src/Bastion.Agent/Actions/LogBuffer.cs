using System.Collections.Concurrent;

namespace Bastion.Agent.Actions;

/// <summary>
/// Hält die letzten Log-Einträge des Agents im Speicher, damit sie sich über „Agent-Log abrufen“ ansehen lassen,
/// ohne Datei-Logging oder Zugriff auf die Ereignisanzeige.
/// </summary>
public sealed class LogBuffer
{
    public const int Capacity = 2000;
    private readonly ConcurrentQueue<string> _lines = new();

    public void Add(string line)
    {
        _lines.Enqueue(line);
        while (_lines.Count > Capacity && _lines.TryDequeue(out _)) { }
    }

    public IReadOnlyList<string> Tail(int count)
    {
        var all = _lines.ToArray();
        return all.Length <= count ? all : all[^count..];
    }

    // ---- Wiederkehrende Warnungen und Fehler für die Geräteseite ----
    /// <summary>Beobachtungsfenster für wiederkehrende Fehler.</summary>
    public static readonly TimeSpan ProblemWindow = TimeSpan.FromHours(24);
    /// <summary>Ab so vielen Vorkommen im Fenster gilt eine Meldung als wiederkehrend.</summary>
    public const int ProblemThreshold = 3;
    private const int MaxProblemKeys = 200;
    private readonly Lock _problemLock = new();
    private readonly Dictionary<string, Problem> _problems = new(StringComparer.Ordinal);

    private sealed class Problem(string level, string source)
    {
        public string Level = level;
        public readonly string Source = source;
        public string Message = "";
        public readonly Queue<DateTimeOffset> Times = new();
    }

    /// <summary>Merkt sich eine Warnung oder einen Fehler. <paramref name="key"/> fasst gleiche Meldungen zusammen (Vorlage ohne Werte).</summary>
    public void Track(string level, string source, string key, string message, DateTimeOffset? at = null)
    {
        var now = at ?? DateTimeOffset.UtcNow;
        lock (_problemLock)
        {
            var id = source + "|" + key;
            if (!_problems.TryGetValue(id, out var p))
            {
                if (_problems.Count >= MaxProblemKeys) Prune(now);
                if (_problems.Count >= MaxProblemKeys) return;
                _problems[id] = p = new Problem(level, source);
            }
            if (level == "ERROR" || level == "CRIT") p.Level = level;
            p.Message = message.Length > 300 ? message[..300] + " …" : message;
            p.Times.Enqueue(now);
            while (p.Times.Count > 1000) p.Times.Dequeue();
        }
    }

    /// <summary>Meldungen, die im Beobachtungsfenster mindestens <see cref="ProblemThreshold"/>-mal vorkamen, häufigste zuerst.</summary>
    public IReadOnlyList<Bastion.Shared.Contracts.AgentProblemDto> RecurringProblems(DateTimeOffset? at = null)
    {
        var now = at ?? DateTimeOffset.UtcNow;
        lock (_problemLock)
        {
            Prune(now);
            return _problems.Values.Where(p => p.Times.Count >= ProblemThreshold)
                .OrderByDescending(p => p.Times.Count)
                .Take(10)
                .Select(p => new Bastion.Shared.Contracts.AgentProblemDto(p.Level.Trim(), p.Source, p.Message, p.Times.Count, p.Times.Last()))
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
    public ILogger CreateLogger(string categoryName) => new BufferLogger(buffer, ShortName(categoryName));
    public void Dispose() { }

    private static string ShortName(string category)
    {
        var dot = category.LastIndexOf('.');
        return dot >= 0 ? category[(dot + 1)..] : category;
    }

    private sealed class BufferLogger(LogBuffer buffer, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var level = logLevel switch
            {
                LogLevel.Information => "INFO ",
                LogLevel.Warning => "WARN ",
                LogLevel.Error => "ERROR",
                LogLevel.Critical => "CRIT ",
                _ => "     ",
            };
            var message = formatter(state, exception);
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {category}: {message}";
            if (exception is not null) line += $" | {exception.GetType().Name}: {exception.Message}";
            buffer.Add(line);
            if (logLevel >= LogLevel.Warning)
            {
                // Gleiche Meldung mit anderen Werten zählt als dieselbe: Vorlage aus dem strukturierten Log nehmen.
                var key = state is IReadOnlyList<KeyValuePair<string, object?>> values
                    && values.FirstOrDefault(v => v.Key == "{OriginalFormat}").Value is string format ? format : message;
                if (exception is not null) key += "|" + exception.GetType().Name;
                buffer.Track(level.Trim(), category, key, exception is null ? message : $"{message} ({exception.Message})");
            }
        }
    }
}
