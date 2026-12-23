using System.Runtime;
using System.Runtime.InteropServices;

namespace Bastion.Agent.Platform;

/// <summary>
/// Gibt Arbeitsspeicher nach großen Aufgaben zurück (ab 0.70.0). Inventar und Schwachstellen-Scan brauchen kurz über 100 MB. Der Agent wartet
/// danach oft stundenlang, und ohne neue Arbeit räumt .NET von selbst nicht auf.
/// </summary>
public static class MemoryRelief
{
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(5);
    private static int _waiting;

    /// <summary>Räumt gleich danach auf. Mehrere Aufgaben kurz hintereinander zählen als eine.</summary>
    public static void Soon()
    {
        if (Interlocked.Exchange(ref _waiting, 1) == 1) return;
        _ = Task.Delay(Delay).ContinueWith(_ => { Interlocked.Exchange(ref _waiting, 0); Now(); }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    internal static void Now()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        // .NET gibt seinen Teil überall selbst zurück. Was native Bibliotheken freigegeben haben, behalten Linux und macOS sonst für später.
        try
        {
            if (OperatingSystem.IsLinux()) _ = malloc_trim(0);
            else if (OperatingSystem.IsMacOS()) _ = malloc_zone_pressure_relief(0, 0);
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { } // musl kennt das nicht
    }

    [DllImport("libc")]
    private static extern int malloc_trim(nuint pad);

    [DllImport("libSystem")]
    private static extern nuint malloc_zone_pressure_relief(nint zone, nuint goal);
}
