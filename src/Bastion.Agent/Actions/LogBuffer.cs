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
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {category}: {formatter(state, exception)}";
            if (exception is not null) line += $" | {exception.GetType().Name}: {exception.Message}";
            buffer.Add(line);
        }
    }
}
