using Microsoft.Extensions.Logging.EventLog;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Actions;

/// <summary>
/// Ereignisanzeige von Windows, die den Agent nicht mitreißt (ab 0.91.1). Fährt Windows herunter, endet sie vor dem Agent. Jede Meldung würfe dann
/// eine Ausnahme und beendete den Dienst, der sie schreibt. Im eigenen Log des Agents steht die Meldung trotzdem.
/// </summary>
internal sealed class SafeEventLog(ILoggerProvider inner) : ILoggerProvider, ISupportExternalScope
{
    /// <summary>Setzt sich vor die Ereignisanzeige, die der Host angemeldet hat.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static void Use(IServiceCollection services)
    {
        var found = services.Where(d => d.ServiceType == typeof(ILoggerProvider) && d.ImplementationType == typeof(EventLogLoggerProvider)).ToList();
        if (found.Count == 0) return;
        foreach (var one in found) services.Remove(one);
        services.AddSingleton<ILoggerProvider>(sp => new SafeEventLog(new EventLogLoggerProvider(sp.GetRequiredService<IOptions<EventLogSettings>>())));
        // Wie beim Original: nur Warnungen und Fehler.
        services.AddLogging(b => b.AddFilter<SafeEventLog>(null, LogLevel.Warning));
    }

    public ILogger CreateLogger(string categoryName) => new Safe(inner.CreateLogger(categoryName));
    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => (inner as ISupportExternalScope)?.SetScopeProvider(scopeProvider);
    public void Dispose() => inner.Dispose();

    private sealed class Safe(ILogger inner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel)
        {
            try { return inner.IsEnabled(logLevel); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            try { inner.Log(logLevel, eventId, state, exception, formatter); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
        }
    }
}
