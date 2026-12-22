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

    /// <summary><see cref="ShutdownKind"/> oder null, wenn nur der Agent endet. Muss schnell sein: Windows wartet wenige Sekunden auf Dienste.</summary>
    public static async Task<string?> DetectAsync()
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return !SystemIsShuttingDown ? null : await Task.Run(WindowsIsRestarting).WaitAsync(TimeSpan.FromSeconds(1.5)) ? ShutdownKind.Restart : ShutdownKind.Shutdown;
            if (OperatingSystem.IsLinux())
                return (await SystemctlAsync("is-system-running")).Trim() != "stopping" ? null : KindOfJobs(await SystemctlAsync("list-jobs", "--no-legend", "--no-pager"));
            if (OperatingSystem.IsMacOS())
                return await MacShutdown.DetectAsync(RunAsync);
        }
        catch (TimeoutException) { return OperatingSystem.IsWindows() ? ShutdownKind.Shutdown : null; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return null;
    }

    /// <summary>Während des Herunterfahrens steht das Ziel in der Auftragsliste von systemd.</summary>
    internal static string KindOfJobs(string jobs)
        => new[] { "reboot.target", "kexec.target", "soft-reboot.target" }.Any(t => jobs.Contains(t, StringComparison.Ordinal)) ? ShutdownKind.Restart : ShutdownKind.Shutdown;

    /// <summary>Vorgangstyp aus Ereignis 1074 („Neustart“, „restart“ …); der Text hängt von der Sprache des Systems ab.</summary>
    internal static bool IsRestartText(string? type)
        => new[] { "restart", "reboot", "neustart", "neu start", "redémar", "reinici", "riavvi" }.Any(t => (type ?? "").Contains(t, StringComparison.OrdinalIgnoreCase));

    [SupportedOSPlatform("windows")]
    private static bool WindowsIsRestarting()
    {
        try
        {
            // User32 schreibt beim Auslösen Ereignis 1074 mit dem Vorgangstyp (Neustart oder Herunterfahren).
            var query = new EventLogQuery("System", PathType.LogName, "*[System[Provider[@Name='User32'] and (EventID=1074) and TimeCreated[timediff(@SystemTime) <= 900000]]]") { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            using var record = reader.ReadEvent();
            return record is not null && IsRestartText(record.Properties.ElementAtOrDefault(4)?.Value as string);
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException) { return false; }
    }

    private static Task<string> SystemctlAsync(params string[] args) => RunAsync("systemctl", args);

    private static async Task<string> RunAsync(string file, string[] args)
    {
        var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{file} ließ sich nicht starten.");
        return await p.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(3));
    }
}

/// <summary>Windows-Dienst, der sich merkt, ob das System herunterfährt oder nur der Dienst gestoppt wird.</summary>
[SupportedOSPlatform("windows")]
internal sealed class ShutdownAwareServiceLifetime(IHostEnvironment environment, IHostApplicationLifetime applicationLifetime, ILoggerFactory loggerFactory,
    IOptions<HostOptions> options, IOptions<WindowsServiceLifetimeOptions> serviceOptions)
    : WindowsServiceLifetime(environment, applicationLifetime, loggerFactory, options, serviceOptions)
{
    protected override void OnShutdown()
    {
        ShutdownWatcher.SystemIsShuttingDown = true;
        base.OnShutdown();
    }
}
