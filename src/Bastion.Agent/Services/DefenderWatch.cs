using System.Diagnostics.Eventing.Reader;
using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Agent.Platform.Inventory;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Services;

/// <summary>
/// Meldet neue Funde von Microsoft Defender gleich, statt erst mit dem nächsten Inventar (ab 0.106.0). Windows schreibt jeden Fund ins Ereignisprotokoll, der Agent
/// liest dann den Reiter „Virenscanner“ neu. Ohne Fund kostet das nichts.
/// </summary>
public sealed class DefenderWatch(InventoryCollector inventory, ILogger<DefenderWatch> logger, TimeProvider time) : BackgroundService
{
    private const string LogName = "Microsoft-Windows-Windows Defender/Operational";
    /// <summary>1116 = gefunden, 1117 = behandelt, 1118 und 1119 = Behandeln gescheitert. 1006 bis 1008 schreiben Prüfungen, 1015 der Verhaltensschutz.</summary>
    internal const string Query = "*[System[(EventID=1006 or EventID=1007 or EventID=1008 or EventID=1015 or EventID=1116 or EventID=1117 or EventID=1118 or EventID=1119)]]";
    /// <summary>Auf jeden Fund folgen mehrere Ereignisse. Gelesen wird, sobald kurz Ruhe ist, bei einer langen Reihe spätestens nach einer Minute.</summary>
    internal static readonly TimeSpan Quiet = TimeSpan.FromSeconds(4), Longest = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();
    private DateTimeOffset? _first, _last;
    private int _events;
    private readonly HashSet<string> _told = new(StringComparer.Ordinal);
    private volatile Func<InventoryDto, Task>? _send;

    public void Connected(Func<InventoryDto, Task> send) => _send = send;
    public void Disconnected() => _send = null;

    internal void Noticed()
    {
        lock (_gate) { _first ??= time.GetUtcNow(); _last = time.GetUtcNow(); _events++; }
    }

    /// <summary>Ist es Zeit zu lesen? Die Zählung beginnt dann von vorn.</summary>
    internal int Due(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_first is not { } first || _last is not { } last || now - last < Quiet && now - first < Longest) return 0;
            var count = _events;
            (_first, _last, _events) = (null, null, 0);
            return count;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return;
        await Task.Yield();
        using var watcher = Start();
        if (watcher is null) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2), time);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                // Ohne Verbindung bleibt es vorgemerkt.
                if (_send is not { } send || Due(time.GetUtcNow()) is not (> 0 and var count)) continue;
                try { await ReportAsync(send, count); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogInformation("Neue Funde von Defender nicht gemeldet, sie kommen mit dem nächsten Inventar: {Message}", ex.Message);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    [SupportedOSPlatform("windows")]
    private EventLogWatcher? Start()
    {
        EventLogWatcher? watcher = null;
        try
        {
            watcher = new EventLogWatcher(new EventLogQuery(LogName, PathType.LogName, Query));
            watcher.EventRecordWritten += (_, e) => { using var record = e.EventRecord; if (record is not null) Noticed(); };
            watcher.Enabled = true;
            logger.LogDebug("Neue Funde von Defender liest der Agent im Ereignisprotokoll mit");
            return watcher;
        }
        // Ohne Defender gibt es auch das Protokoll nicht.
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or InvalidOperationException)
        {
            logger.LogDebug("Funde von Defender lassen sich nicht mitlesen: {Message}", ex.Message);
            watcher?.Dispose();
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private async Task ReportAsync(Func<InventoryDto, Task> send, int count)
    {
        var (state, gap) = Gaps.Watch(AntivirusCollector.Collect);
        if (state is null || gap) { logger.LogDebug("Defender: {Count} neue Ereignisse, der Stand ließ sich gerade nicht lesen", count); return; }
        var json = JsonSerializer.Serialize(state, CleanTextConverter.Web);
        SystemInventory.Fresh?.Invoke(AvArea.Area, json);
        await send(inventory.Area(AvArea.Area, json));
        logger.LogInformation("Defender: {Count} neue Ereignisse, Stand gemeldet ({Threats} Funde, {Open} offen)", count, state.Threats?.Count ?? 0, state.Threats?.Count(t => t.State == "open") ?? 0);
        foreach (var t in (state.Threats ?? []).Where(t => t.Allow == AvThreatDto.Ignored && _told.Add(t.Threat)))
            logger.LogWarning("Defender: {Name} ({Threat}) ist als zugelassen eingetragen, Defender hat sie trotzdem gesperrt. Hier hilft nur eine Ausnahme.", t.Name, t.Threat);
    }
}
