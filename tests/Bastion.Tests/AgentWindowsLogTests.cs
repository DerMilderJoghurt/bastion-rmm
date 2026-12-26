using System.Runtime.InteropServices;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;

namespace Bastion.Tests;

/// <summary>Funde aus dem Test auf echtem Windows (ab Agent 0.91.1).</summary>
public class AgentWindowsLogTests
{
    [Theory]
    [InlineData(0, true, false)]
    [InlineData(-2147023834, true, false)] // 0x80070426, der Zeitdienst läuft nicht
    [InlineData(1062, true, false)]
    [InlineData(unchecked((int)0xC000013A), true, true)]
    [InlineData(1073807364, true, true)]
    [InlineData(1, false, false)]
    [InlineData(143, false, true)]
    [InlineData(-1, false, true)]
    public void Exit_codes_of_ended_programs(int code, bool windows, bool killed) => Assert.Equal(killed, Gaps.Killed(code, windows));

    [Fact]
    public void Empty_messages_show_the_code()
    {
        Assert.Contains("0x800706BA", LogBufferProvider.Reason(new COMException("", unchecked((int)0x800706BA))));
        Assert.Equal("Der RPC-Server ist nicht verfügbar. (0x800706BA)", LogBufferProvider.Reason(new COMException("Der RPC-Server ist nicht verfügbar.", unchecked((int)0x800706BA))));
        Assert.Equal("Schon da (0x800706BA)", LogBufferProvider.Reason(new COMException("Schon da (0x800706BA)", unchecked((int)0x800706BA))));
        Assert.Equal("Datei fehlt", LogBufferProvider.Reason(new IOException("Datei fehlt")));
    }

    private sealed class Closed : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => throw new InvalidOperationException("Cannot open log for source 'x'.");
    }

    [Fact]
    public void A_closed_event_log_does_not_stop_the_agent()
    {
        using (var plain = LoggerFactory.Create(b => b.AddProvider(new Closed()))) Assert.Throws<AggregateException>(() => plain.CreateLogger("a").LogWarning("x"));
        using var safe = LoggerFactory.Create(b => b.AddProvider(new SafeEventLog(new Closed())));
        safe.CreateLogger("a").LogWarning("x");
    }

    [Fact]
    public void The_event_log_of_the_host_is_replaced_once()
    {
#pragma warning disable CA1416 // nur die Anmeldung, geschrieben wird nichts
        var services = new ServiceCollection().AddLogging(b => b.AddEventLog());
        Assert.Contains(services, d => d.ImplementationType == typeof(EventLogLoggerProvider));
        SafeEventLog.Use(services);
#pragma warning restore CA1416
        Assert.DoesNotContain(services, d => d.ImplementationType == typeof(EventLogLoggerProvider));
        Assert.Single(services, d => d.ServiceType == typeof(ILoggerProvider));
    }
}
