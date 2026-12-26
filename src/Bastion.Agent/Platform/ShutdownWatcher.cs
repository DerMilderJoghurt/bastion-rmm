using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Runtime.Versioning;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Platform;

/// <summary>
/// Erkennt beim Beenden des Agents, ob das ganze Gerät herunterfährt oder neu startet (ab 0.47.0). Wird nur der Dienst
/// gestoppt oder fällt das Gerät aus, gibt es keine Meldung und der Server wertet es als nicht mehr erreichbar.
/// </summary>
public static class ShutdownWatcher
{
    /// <summary>Windows: gesetzt, wenn die Dienststeuerung das Herunterfahren des Systems meldet.</summary>
    internal static volatile bool SystemIsShuttingDown;

    /// <summary>Windows: Jemand hat den Dienst beendet, der Agent endet also nicht von selbst (ab 0.88.0).</summary>
    internal static volatile bool StopRequested;

    /// <summary>Windows: Art des zuletzt ausgelösten Vorgangs, laufend mitgelesen (<see cref="WindowsShutdownEvents"/>).</summary>
    internal static volatile string? Announced;

    /// <summary>
    /// <see cref="ShutdownKind"/> oder null, wenn nur der Agent endet oder die Art nicht feststeht. Muss schnell sein: Windows wartet wenige
    /// Sekunden auf Dienste. Geraten wird nicht: Ein falsches „Heruntergefahren“ würde einen Ausfall verdecken.
    /// </summary>
    public static async Task<string?> DetectAsync()
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return !SystemIsShuttingDown ? null : Announced ?? await Task.Run(WindowsShutdownEvents.ReadLatest).WaitAsync(TimeSpan.FromSeconds(1.5));
            if (OperatingSystem.IsLinux())
                return (await SystemctlAsync("is-system-running")).Trim() != "stopping" ? null : KindOfJobs(await SystemctlAsync("list-jobs", "--no-legend", "--no-pager"));
            if (OperatingSystem.IsMacOS())
                return await MacShutdown.DetectAsync(RunAsync);
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return null;
    }

    /// <summary>Während des Herunterfahrens steht das Ziel in der Auftragsliste von systemd.</summary>
    internal static string? KindOfJobs(string jobs)
    {
        bool Has(params string[] targets) => targets.Any(t => jobs.Contains(t, StringComparison.Ordinal));
        return Has("reboot.target", "kexec.target") ? ShutdownKind.Restart : Has("poweroff.target", "halt.target") ? ShutdownKind.Shutdown : null;
    }

    /// <summary>Vorgangstyp aus Ereignis 1074 („Neustart“, „restart“ …); der Text hängt von der Sprache des Systems ab.</summary>
    internal static bool IsRestartText(string? type)
        => new[] { "restart", "reboot", "neustart", "neu start", "redémar", "reinici", "riavvi" }.Any(t => (type ?? "").Contains(t, StringComparison.OrdinalIgnoreCase));

    /// <summary>Ereignis von User32: 1074 = ausgelöst (Vorgangstyp an fünfter Stelle), 1075 = abgebrochen.</summary>
    internal static string? KindOfEvent(int id, string? type)
        => id != 1074 || string.IsNullOrWhiteSpace(type) ? null : IsRestartText(type) ? ShutdownKind.Restart : ShutdownKind.Shutdown;

    private static Task<string> SystemctlAsync(params string[] args) => RunAsync("systemctl", args);

    private static async Task<string> RunAsync(string file, string[] args)
    {
        var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Bastion.Agent.Actions.VerboseLog.Start(psi) ?? throw new InvalidOperationException($"{file} ließ sich nicht starten.");
        return await p.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(3));
    }
}

/// <summary>
/// Liest unter Windows mit, wenn jemand einen Neustart oder das Herunterfahren auslöst (ab 0.65.0). Erst beim Beenden nachzusehen
/// ist zu spät: Die Ereignisanzeige beendet sich gleichzeitig mit dem Agent und antwortet dann nicht mehr.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsShutdownEvents(ILogger<WindowsShutdownEvents> logger) : IHostedService, IDisposable
{
    private EventLogWatcher? _watcher;

    /// <summary>Nur seit dem Start des Systems, der Neustart davor zählt nicht mehr.</summary>
    private static EventLogQuery Query() => new("System", PathType.LogName,
        $"*[System[Provider[@Name='User32'] and (EventID=1074 or EventID=1075) and TimeCreated[timediff(@SystemTime) <= {Environment.TickCount64}]]]");

    public Task StartAsync(CancellationToken ct)
    {
        try
        {
            // Auch schon vorhandene Ereignisse: Ein geplanter Neustart kann vor dem Start des Agents ausgelöst worden sein.
            _watcher = new EventLogWatcher(Query(), null, true);
            _watcher.EventRecordWritten += (_, e) =>
            {
                using var record = e.EventRecord;
                if (record is null) { logger.LogDebug("Ereignis nicht lesbar: {Message}", e.EventException?.Message); return; }
                ShutdownWatcher.Announced = KindOf(record);
            };
            _watcher.Enabled = true;
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException) { logger.LogWarning("Neustarts lassen sich nicht mitlesen: {Message}", ex.Message); }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

    public void Dispose() => _watcher?.Dispose();

    internal static string? ReadLatest()
    {
        try
        {
            var query = Query();
            query.ReverseDirection = true;
            using var reader = new EventLogReader(query);
            using var record = reader.ReadEvent();
            return record is null ? null : KindOf(record);
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException) { return null; }
    }

    private static string? KindOf(EventRecord record) => ShutdownWatcher.KindOfEvent(record.Id, record.Properties.ElementAtOrDefault(4)?.Value as string);
}

/// <summary>Windows-Dienst, der sich merkt, ob das System herunterfährt oder nur der Dienst gestoppt wird.</summary>
[SupportedOSPlatform("windows")]
internal sealed class ShutdownAwareServiceLifetime(IHostEnvironment environment, IHostApplicationLifetime lifetime, ILoggerFactory loggerFactory,
    IOptions<HostOptions> options, IOptions<WindowsServiceLifetimeOptions> serviceOptions)
    : WindowsServiceLifetime(environment, lifetime, loggerFactory, options, serviceOptions)
{
    private readonly IHostApplicationLifetime _host = lifetime;

    /// <summary>Endet der Agent von selbst, ruft der Host das hier auch auf, dann ist er aber schon am Beenden.</summary>
    protected override void OnStop()
    {
        if (!_host.ApplicationStopping.IsCancellationRequested) ShutdownWatcher.StopRequested = true;
        base.OnStop();
    }

    protected override void OnShutdown()
    {
        ShutdownWatcher.SystemIsShuttingDown = true;
        base.OnShutdown();
    }
}
