using System.Diagnostics;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Taskmanager: Prozesse mit CPU-Anteil und Speicher, dazu die Auslastung des Geräts. Die CPU-Werte ergeben sich aus dem
/// Unterschied zur letzten Abfrage; bei der ersten (oder einer sehr alten) wird kurz zweimal gemessen.
/// </summary>
public sealed class ProcessActions
{
    private const int MaxProcesses = 500;
    private static readonly HashSet<string> Critical = new(StringComparer.OrdinalIgnoreCase) { "csrss", "wininit", "smss", "lsass", "services", "winlogon" };
    private readonly Lock _lock = new();
    private Sample? _last;
    private readonly Dictionary<(int Pid, long Start), string?> _owners = new();

    private sealed record Sample(
        long Ticks,
        Dictionary<int, TimeSpan> Cpu,
        (long Idle, long Total)? SystemCpu,
        (long Read, long Write)? Disk,
        (long Rx, long Tx) Net);

    public AgentActionResult List()
    {
        lock (_lock)
        {
            var before = _last;
            if (before is null || Stopwatch.GetElapsedTime(before.Ticks) > TimeSpan.FromSeconds(30))
            {
                before = Take(out _);
                Thread.Sleep(500);
            }
            var now = Take(out var processes);
            _last = now;
            var seconds = Math.Max(0.05, Stopwatch.GetElapsedTime(before.Ticks, now.Ticks).TotalSeconds);
            var cores = Environment.ProcessorCount;

            var list = new List<ProcessDto>(processes.Count);
            var alive = new HashSet<(int, long)>();
            foreach (var p in processes)
            {
                try
                {
                    var cpu = 0.0;
                    if (now.Cpu.TryGetValue(p.Id, out var t1) && before.Cpu.TryGetValue(p.Id, out var t0) && t1 >= t0)
                        cpu = Math.Min(100, 100.0 * (t1 - t0).TotalSeconds / seconds / cores);
                    var key = (p.Id, StartTicks(p));
                    alive.Add(key);
                    if (!_owners.TryGetValue(key, out var owner)) _owners[key] = owner = Owner(p);
                    list.Add(new ProcessDto(p.Id, Name(p), Math.Round(cpu, 1), Safe(() => p.WorkingSet64), owner, OperatingSystem.IsWindows() ? Safe(() => p.SessionId) : 0));
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                finally { p.Dispose(); }
            }
            foreach (var key in _owners.Keys.Where(k => !alive.Contains(k)).ToList()) _owners.Remove(key);

            var load = new SystemLoadDto(
                Cpu: SystemCpu(before.SystemCpu, now.SystemCpu, list),
                MemoryUsed: Memory().Used,
                MemoryTotal: Memory().Total,
                DiskRead: Rate(before.Disk?.Read, now.Disk?.Read, seconds),
                DiskWrite: Rate(before.Disk?.Write, now.Disk?.Write, seconds),
                NetReceive: Rate(before.Net.Rx, now.Net.Rx, seconds),
                NetSend: Rate(before.Net.Tx, now.Net.Tx, seconds));
            var top = list.OrderByDescending(p => p.Cpu).ThenByDescending(p => p.Memory).Take(MaxProcesses).ToList();
            return new AgentActionResult(true, $"{list.Count} Prozesse",
                JsonSerializer.Serialize(new ProcessSnapshot(load, top, list.Count), JsonSerializerOptions.Web));
        }
    }

    public static AgentActionResult Kill(IReadOnlyDictionary<string, string> args)
    {
        if (!args.TryGetValue("pid", out var raw) || !int.TryParse(raw, out var pid) || pid <= 4)
            return new AgentActionResult(false, "Ungültige Prozess-ID.");
        if (pid == Environment.ProcessId) return new AgentActionResult(false, "Der Agent beendet sich nicht selbst.");
        try
        {
            using var p = Process.GetProcessById(pid);
            var name = Name(p);
            if (OperatingSystem.IsWindows() && Critical.Contains(name))
                return new AgentActionResult(false, $"„{name}“ ist ein kritischer Systemprozess. Beenden würde Windows abstürzen lassen.");
            p.Kill(entireProcessTree: args.TryGetValue("tree", out var tree) && tree == "1");
            p.WaitForExit(5000);
            return new AgentActionResult(true, $"„{name}“ (PID {pid}) beendet.");
        }
        catch (ArgumentException) { return new AgentActionResult(false, "Der Prozess läuft nicht mehr."); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return new AgentActionResult(false, $"Beenden fehlgeschlagen: {ex.Message}");
        }
    }

    // ---- Messen ----
    private static Sample Take(out List<Process> processes)
    {
        var ticks = Stopwatch.GetTimestamp();
        processes = Process.GetProcesses().ToList();
        var cpu = new Dictionary<int, TimeSpan>(processes.Count);
        foreach (var p in processes)
        {
            try { cpu[p.Id] = p.TotalProcessorTime; } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        }
        return new Sample(ticks, cpu, SystemCpuTimes(), DiskBytes(), NetBytes());
    }

    private static double SystemCpu((long Idle, long Total)? a, (long Idle, long Total)? b, List<ProcessDto> list)
    {
        if (a is { } x && b is { } y && y.Total > x.Total)
            return Math.Round(Math.Clamp(100.0 * (1 - (double)(y.Idle - x.Idle) / (y.Total - x.Total)), 0, 100), 1);
        return Math.Round(Math.Min(100, list.Where(p => p.Pid > 0).Sum(p => p.Cpu)), 1);
    }

    private static long Rate(long? a, long? b, double seconds)
        => a is { } x && b is { } y && y >= x ? (long)((y - x) / seconds) : -1;

    private static (long Idle, long Total)? SystemCpuTimes()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;
                return (idle, kernel + user); // Kernel enthält Leerlauf
            }
            if (OperatingSystem.IsLinux())
            {
                var parts = File.ReadLines("/proc/stat").First().Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(long.Parse).ToArray();
                return (parts[3] + (parts.Length > 4 ? parts[4] : 0), parts.Sum());
            }
        }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException) { }
        return null;
    }

    private static (long Used, long Total) Memory()
    {
        if (OperatingSystem.IsWindows())
        {
            var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref m)) return ((long)(m.TotalPhys - m.AvailPhys), (long)m.TotalPhys);
        }
        if (OperatingSystem.IsLinux())
        {
            try
            {
                long total = 0, available = 0;
                foreach (var line in File.ReadLines("/proc/meminfo"))
                {
                    if (line.StartsWith("MemTotal:")) total = KiB(line);
                    else if (line.StartsWith("MemAvailable:")) available = KiB(line);
                }
                return (total - available, total);
            }
            catch (IOException) { }
        }
        var info = GC.GetGCMemoryInfo();
        return (-1, info.TotalAvailableMemoryBytes);
        static long KiB(string line) => long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) * 1024;
    }

    private static (long Read, long Write)? DiskBytes()
    {
        try
        {
            if (OperatingSystem.IsWindows()) return WindowsDiskBytes();
            if (OperatingSystem.IsLinux())
            {
                long read = 0, write = 0;
                foreach (var line in File.ReadLines("/proc/diskstats"))
                {
                    var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (f.Length < 10) continue;
                    var dev = f[2];
                    // Nur ganze Platten zählen, keine Partitionen oder virtuellen Geräte.
                    if (!Directory.Exists($"/sys/block/{dev}") || dev.StartsWith("loop") || dev.StartsWith("ram") || dev.StartsWith("dm-")) continue;
                    read += long.Parse(f[5]) * 512;
                    write += long.Parse(f[9]) * 512;
                }
                return (read, write);
            }
        }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException or ManagementException or COMException) { }
        return null;
    }

    [SupportedOSPlatform("windows")]
    private static (long Read, long Write)? WindowsDiskBytes()
    {
        using var searcher = new ManagementObjectSearcher("SELECT DiskReadBytesPersec, DiskWriteBytesPersec FROM Win32_PerfRawData_PerfDisk_PhysicalDisk WHERE Name = '_Total'");
        foreach (var o in searcher.Get())
            return (Convert.ToInt64(o["DiskReadBytesPersec"] ?? 0L), Convert.ToInt64(o["DiskWriteBytesPersec"] ?? 0L));
        return null;
    }

    private static (long Rx, long Tx) NetBytes()
    {
        long rx = 0, tx = 0;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel || nic.OperationalStatus != OperationalStatus.Up) continue;
                var s = nic.GetIPStatistics();
                rx += s.BytesReceived; tx += s.BytesSent;
            }
        }
        catch (NetworkInformationException) { }
        return (rx, tx);
    }

    // ---- Angaben zum Prozess ----
    private static string Name(Process p)
    {
        try
        {
            if (p.Id == 0) return "Leerlaufprozess";
            var name = p.ProcessName;
            // Unter Linux liefert .NET bei langen Namen die ganze Befehlszeile: nur das Programm zeigen.
            if (!OperatingSystem.IsWindows() && name.Contains(' ')) name = Path.GetFileName(name.Split(' ')[0]);
            return name.Length > 80 ? name[..80] : name;
        }
        catch (InvalidOperationException) { return "?"; }
    }

    private static long StartTicks(Process p)
    {
        try { return p.StartTime.Ticks; } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return 0; }
    }

    private static T Safe<T>(Func<T> get) where T : struct
    {
        try { return get(); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return default; }
    }

    private static string? Owner(Process p)
    {
        try
        {
            if (OperatingSystem.IsWindows()) return WindowsOwner(p.Id);
            if (OperatingSystem.IsLinux())
            {
                var uid = File.ReadLines($"/proc/{p.Id}/status").FirstOrDefault(l => l.StartsWith("Uid:"))?.Split('\t', ' ', StringSplitOptions.RemoveEmptyEntries)[1];
                return uid is null ? null : LinuxUsers().GetValueOrDefault(uid, uid);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        return null;
    }

    private static Dictionary<string, string>? _passwd;
    private static DateTime _passwdRead;
    private static Dictionary<string, string> LinuxUsers()
    {
        if (_passwd is null || DateTime.UtcNow - _passwdRead > TimeSpan.FromMinutes(5))
        {
            _passwd = File.ReadLines("/etc/passwd").Select(l => l.Split(':')).Where(f => f.Length > 2).GroupBy(f => f[2]).ToDictionary(g => g.Key, g => g.First()[0]);
            _passwdRead = DateTime.UtcNow;
        }
        return _passwd;
    }

    [SupportedOSPlatform("windows")]
    private static string? WindowsOwner(int pid)
    {
        const uint QueryLimited = 0x1000, TokenQuery = 0x0008;
        var process = OpenProcess(QueryLimited, false, pid);
        if (process == IntPtr.Zero) return null;
        try
        {
            if (!OpenProcessToken(process, TokenQuery, out var token)) return null;
            try
            {
                using var identity = new WindowsIdentity(token);
                var name = identity.Name;
                var slash = name.IndexOf('\\');
                // „NT-AUTORITÄT\SYSTEM“ → „SYSTEM“, „PC\Anna“ → „Anna“
                return slash >= 0 ? name[(slash + 1)..] : name;
            }
            finally { CloseHandle(token); }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) { return null; }
        finally { CloseHandle(process); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
}
