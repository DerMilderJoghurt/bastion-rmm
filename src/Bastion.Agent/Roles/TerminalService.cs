using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Agent.Platform.Inventory;
using Bastion.Agent.Remote.Windows;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Roles;

/// <summary>Terminalserver. Sitzungen und Profile auf dem Server selbst liest der Agent direkt, das geht auch ohne Verbindungsbroker. Alles andere kommt aus rds.ps1.</summary>
internal sealed class TerminalService() : PowerShellService(ServerServices.Rds, () => DeviceHealth.TerminalServer() == true)
{
    private const char Join = ServerServices.Join;

    public override async Task<ServiceStateDto> ReadAsync()
    {
        var state = await base.ReadAsync();
        if (OperatingSystem.IsWindows()) await AddAsync(state);
        return state;
    }

    [SupportedOSPlatform("windows")]
    private static async Task AddAsync(ServiceStateDto state)
    {
        var errors = state.Errors ?? [];
        try { state.Tables["sessions"] = await SessionsAsync(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { errors["sessions"] = ex.Message; }
        try { state.Tables["profiles"] = [.. Profiles(), .. state.Tables.GetValueOrDefault("profiles") ?? []]; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { errors["profiles"] = ex.Message; }
        if (state.Errors is null) foreach (var (what, why) in errors) RoleServices.Log?.Invoke(LogLevel.Information, $"Terminalserver, {what}: {why}");
    }

    // ---- Sitzungen ----
    private sealed record Use(double Cpu, long Memory, IReadOnlyList<string> Programs);

    [SupportedOSPlatform("windows")]
    private static async Task<List<Dictionary<string, object?>>> SessionsAsync()
    {
        var sessions = TerminalSessionActions.Sessions();
        var use = await UseAsync([.. sessions.Select(s => (int)s.Id)]);
        return [.. sessions.Select(s => Row(s, use.GetValueOrDefault((int)s.Id)))];
    }

    private static Dictionary<string, object?> Row(TerminalSessionDto s, Use? use) => new()
    {
        ["id"] = $"{s.Id}{Join}{s.User}", ["title"] = s.User, ["session"] = (long)s.Id, ["since"] = s.Logon?.ToUnixTimeMilliseconds(), ["idle"] = IdleText(s.IdleSeconds), ["idleSeconds"] = s.IdleSeconds, ["device"] = s.Client ?? (s.Console ? "Am Server selbst" : null),
        ["cpu"] = use is null ? null : Math.Round(use.Cpu, 1), ["memory"] = use?.Memory, ["programs"] = use is null ? null : string.Join('\n', use.Programs), ["stateKey"] = s.State == "disconnected" ? "disconnected" : "active",
        ["state"] = s.State switch { "active" => "Aktiv", "connected" => "Verbunden", "disconnected" => "Getrennt", _ => "Anderer Stand" }, ["tone"] = s.State switch { "active" => "ok", "disconnected" => "warn", _ => "info" },
    };

    internal static string? IdleText(long? seconds) => seconds switch
    {
        null => null, < 60 => "Keiner", < 3600 => $"{seconds / 60} Min.", < 86400 => seconds % 3600 < 60 ? $"{seconds / 3600} Std." : $"{seconds / 3600} Std. {seconds % 3600 / 60} Min.", < 172800 => "1 Tag", _ => $"{seconds / 86400} Tage",
    };

    /// <summary>Prozessor, Arbeitsspeicher und Programme je Sitzung, der Prozessor über eine Sekunde gemessen.</summary>
    private static async Task<Dictionary<int, Use>> UseAsync(IReadOnlyCollection<int> sessions)
    {
        static Dictionary<int, TimeSpan> Times(IEnumerable<Process> all) => all.Select(p => { try { return (p.Id, Time: (TimeSpan?)p.TotalProcessorTime); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return (p.Id, null); } }).Where(t => t.Time is not null).ToDictionary(t => t.Id, t => t.Time!.Value);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var all = Process.GetProcesses();
        try
        {
            var mine = all.Select(p => { try { return (Process: p, Session: p.SessionId); } catch (InvalidOperationException) { return (Process: p, Session: -1); } }).Where(p => sessions.Contains(p.Session)).ToList();
            var clock = Stopwatch.StartNew();
            var before = Times(mine.Select(p => p.Process));
            await Task.Delay(1000);
            var seconds = clock.Elapsed.TotalSeconds * Environment.ProcessorCount;
            var after = new Dictionary<int, TimeSpan>();
            foreach (var (process, _) in mine) process.Refresh();
            foreach (var (id, time) in Times(mine.Select(p => p.Process))) after[id] = time;
            return mine.GroupBy(p => p.Session).ToDictionary(g => g.Key, g => new Use(
                Math.Min(100, g.Sum(p => after.TryGetValue(p.Process.Id, out var b) && before.TryGetValue(p.Process.Id, out var a) ? (b - a).TotalSeconds : 0) / seconds * 100),
                g.Sum(p => { try { return p.Process.WorkingSet64; } catch (InvalidOperationException) { return 0L; } }),
                [.. g.Select(p => ProgramOf(p.Process, windows)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).Take(30)]));
        }
        finally { foreach (var p in all) p.Dispose(); }
    }

    /// <summary>Name eines Programms, das der Benutzer gestartet hat. Was zu Windows selbst gehört, zählt nicht.</summary>
    private static string? ProgramOf(Process process, string windows)
    {
        try
        {
            if (process.MainModule is not { FileName: { } path } module || path.StartsWith(windows, StringComparison.OrdinalIgnoreCase)) return null;
            return CleanText.Of(module.FileVersionInfo.FileDescription) is { Length: > 0 and < 100 } name ? name.Trim() : process.ProcessName;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or FileNotFoundException) { return null; }
    }

    // ---- Profile ----
    [SupportedOSPlatform("windows")]
    private static IEnumerable<Dictionary<string, object?>> Profiles() => Areas.ProfilesWindows().Select(p =>
    {
        string Text(string key) => p.GetValueOrDefault(key) as string ?? "";
        var (sid, used) = (Text("id"), Text("state") == "In Benutzung");
        // Ohne Konto bleibt nur die SID als Name.
        var gone = Text("title").StartsWith("S-1-", StringComparison.Ordinal);
        return new Dictionary<string, object?>
        {
            ["id"] = sid, ["title"] = gone ? Path.GetFileName(Text("path")) : Text("title"), ["kind"] = "Auf diesem Server", ["size"] = p.GetValueOrDefault("size"), ["path"] = Text("path"), ["inUse"] = used ? 1L : 0L, ["disk"] = 0L,
            ["last"] = p.GetValueOrDefault("used") switch { DateTime at => new DateTimeOffset(at).ToUnixTimeMilliseconds(), DateTimeOffset at => at.ToUnixTimeMilliseconds(), long ms => ms, _ => null },
            ["state"] = gone && !used ? "Konto gelöscht" : Text("state"), ["tone"] = used ? "info" : gone || Text("tone") == "warn" ? "warn" : "ok", ["locked"] = used ? null : p.GetValueOrDefault("locked"),
        };
    });

    // ---- Aufträge ----
    public override async Task<RoleResult> RunAsync(RoleOrder order)
    {
        if (!OperatingSystem.IsWindows()) return await base.RunAsync(order);
        return order.Op.Key switch
        {
            "session.message" => Message(order, "Nachricht vom Support", order.Values["text"]),
            "session.disconnect" => Each(order, "Getrennt. Die Programme laufen weiter.", Disconnect),
            "session.logoff" => await LogoffAsync(order),
            "profile.delete" => await DeleteAsync(order),
            _ => await base.RunAsync(order),
        };
    }

    /// <summary>Sitzungsnummern vergibt Windows neu. Deshalb steht der Benutzer mit in der Kennung und muss noch stimmen.</summary>
    [SupportedOSPlatform("windows")]
    private static RoleResult Each(RoleOrder order, string done, Func<uint, string?> run)
    {
        var failed = new Dictionary<string, string>();
        var now = TerminalSessionActions.Sessions();
        foreach (var key in order.Ids)
        {
            var (id, user) = Parts(key);
            var why = now.Any(s => s.Id == id && s.User.Equals(user, StringComparison.OrdinalIgnoreCase)) ? run(id) : $"{user} ist in dieser Sitzung nicht mehr angemeldet.";
            if (why is not null) failed[key] = why;
        }
        return new(done, Failed: failed.Count > 0 ? failed : null);
    }

    internal static (uint Id, string User) Parts(string key)
    {
        var at = key.IndexOf(Join);
        return at > 0 && uint.TryParse(key[..at], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? (id, key[(at + 1)..]) : (0, key);
    }

    [SupportedOSPlatform("windows")]
    private static string? Disconnect(uint id) => Native.WTSDisconnectSession(IntPtr.Zero, id, true) ? null : $"Windows hat das abgelehnt (Fehler {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}).";

    [SupportedOSPlatform("windows")]
    private static RoleResult Message(RoleOrder order, string title, string text)
    {
        return Each(order, "Die Nachricht ist unterwegs.", Send);
        [SupportedOSPlatform("windows")]
        string? Send(uint id) => Native.WTSSendMessage(IntPtr.Zero, id, title, title.Length * 2, text, text.Length * 2, Native.MB_ICONINFORMATION | Native.MB_SETFOREGROUND | Native.MB_TOPMOST, 0, out _, false) ? null : "Die Nachricht kam nicht an.";
    }

    [SupportedOSPlatform("windows")]
    private static async Task<RoleResult> LogoffAsync(RoleOrder order)
    {
        var minutes = int.Parse(order.Values.GetValueOrDefault("warn") is { Length: > 0 } warn ? warn : "0", CultureInfo.InvariantCulture);
        if (minutes > 0)
        {
            Message(order, "Abmeldung in Kürze", $"Du wirst in {minutes} Minuten abgemeldet. Bitte speichere deine Arbeit.");
            await Task.Delay(TimeSpan.FromMinutes(minutes));
        }
        var results = await Task.WhenAll(order.Ids.Select(async key =>
        {
            var (id, user) = Parts(key);
            return (Key: key, Result: await TerminalSessionActions.LogoffAsync(new Dictionary<string, string> { ["id"] = id.ToString(CultureInfo.InvariantCulture), ["user"] = user }));
        }));
        // Wer nach der Warnung selbst gegangen ist, ist kein Fehler.
        var failed = results.Where(r => !r.Result.Ok && !(minutes > 0 && r.Result.Message.EndsWith("nicht mehr angemeldet.", StringComparison.Ordinal))).ToDictionary(r => r.Key, r => r.Result.Message);
        return new(order.Ids.Count == 1 ? results[0].Result.Message : $"{order.Ids.Count} Benutzer abgemeldet.", Failed: failed.Count > 0 ? failed : null);
    }

    [SupportedOSPlatform("windows")]
    private async Task<RoleResult> DeleteAsync(RoleOrder order)
    {
        var failed = new Dictionary<string, string>();
        var local = order.Ids.Where(i => i.StartsWith("S-1-", StringComparison.Ordinal)).ToList();
        if (local.Count > 0)
        {
            var known = Areas.ProfilesWindows().ToDictionary(p => p.GetValueOrDefault("id") as string ?? "", p => p.GetValueOrDefault("path") as string ?? "");
            foreach (var sid in local)
                if (!known.TryGetValue(sid, out var path)) failed[sid] = "Dieses Profil gibt es nicht mehr.";
                else if (ProfileActions.Delete(sid, path) is { Ok: false } no) failed[sid] = no.Message;
        }
        if (order.Ids.Count > local.Count)
        {
            var disks = await base.RunAsync(order with { Ids = [.. order.Ids.Except(local)] });
            foreach (var (id, why) in disks.Failed ?? []) failed[id] = why;
        }
        return new("Profil gelöscht.", Failed: failed.Count > 0 ? failed : null);
    }
}
