using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Roles;

/// <summary>
/// Dienste im Reiter „Serverrollen“ (ab 0.105.0): was es auf dem Gerät gibt, den Stand lesen und Aufträge ausführen. Geprüft wird jeder Auftrag nach derselben
/// Beschreibung wie auf dem Server. Nach einer Änderung liest der Agent den Dienst neu und schickt den Stand gleich mit.
/// </summary>
internal static class RoleServices
{
    private static readonly IReadOnlyList<IRoleService> All =
    [
        new PowerShellService(ServerServices.Dhcp, () => Windows("DHCPServer")),
        new PowerShellService(ServerServices.Dns, () => Windows("DNS")),
        new PowerShellService(ServerServices.Files, FileServer),
        new PowerShellService(ServerServices.Print, PrintServer),
        new TerminalService(),
        new PowerShellService(ServerServices.Wsus, () => Windows("WsusService")),
        new PowerShellService(ServerServices.Ca, () => Windows("CertSvc")),
        // Den Dienst gibt es schon, sobald das Feature installiert ist. Von selbst startet er erst auf einem Knoten.
        new PowerShellService(ServerServices.Cluster, () => OperatingSystem.IsWindows() && WindowsServices.Installed("ClusSvc", automatic: true)),
        new PowerShellService(ServerServices.Replica, () => OperatingSystem.IsWindows() && DeviceHealth.IsServer() == true && WindowsServices.Installed("vmms")),
        new PowerShellService(ServerServices.Mssql, () => OperatingSystem.IsWindows() && ServicePrograms.Find("sqlservr.exe").Count > 0),
        new DatabaseRoleService(ServerServices.Postgres, "pg_ctl.exe", "postgres.exe"),
        new DatabaseRoleService(ServerServices.Mysql, "mysqld.exe", "mysqld-nt.exe", "mariadbd.exe"),
        new PowerShellService(ServerServices.Exchange, () => Windows("MSExchangeADTopology")),
        new WebRoleService(ServerServices.Web),
    ];

    private static bool FileServer() => OperatingSystem.IsWindows() && DeviceHealth.IsServer() == true && (WindowsServices.Installed("SrmSvc") || Shares(0).Any(n => !n.Equals("print$", StringComparison.OrdinalIgnoreCase)));
    private static bool PrintServer() => OperatingSystem.IsWindows() && DeviceHealth.IsServer() == true && Shares(1).Any();

    /// <summary>Eingerichtete Freigaben ohne WMI, das auf manchen Geräten beschädigt ist. SYSVOL und NETLOGON gehören zum Active Directory. Verwaltungsfreigaben wie C$ stehen hier nicht.</summary>
    /// <param name="type">0 = Ordner, 1 = Drucker.</param>
    [SupportedOSPlatform("windows")]
    private static IEnumerable<string> Shares(int type)
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\LanmanServer\Shares");
        return key is null ? [] : [.. key.GetValueNames().Where(n => n.ToUpperInvariant() is not ("SYSVOL" or "NETLOGON") && key.GetValue(n) is string[] parts && parts.Contains($"Type={type}", StringComparer.OrdinalIgnoreCase))];
    }

    private static bool Windows(string service) => OperatingSystem.IsWindows() && WindowsServices.Installed(service);

    /// <summary>Meldungen fürs Log, setzt der InventoryCollector.</summary>
    internal static Action<LogLevel, string>? Log { get; set; }

    public static IRoleService? Find(string? key) => All.FirstOrDefault(s => s.Service.Key == key);

    /// <summary>Dienste, die es hier gibt.</summary>
    public static List<IRoleService> Present()
        => [.. All.Where(s =>
        {
            try { return s.Here(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { Log?.Invoke(LogLevel.Warning, $"{s.Service.Title}: nicht geprüft, ob es das hier gibt ({ex.Message})"); return false; }
        })];

    public static async Task<AgentActionResult> ListAsync(IReadOnlyDictionary<string, string> args)
    {
        if (Find(args.GetValueOrDefault("service")) is not { } role) return new(false, "Diesen Dienst kennt der Agent nicht.");
        // Der Server wartet auf einen langen Auftrag und braucht dafür nicht jedes Mal den ganzen Stand.
        if (args.GetValueOrDefault("run") is { Length: > 0 } wanted) return Runs.TryGetValue(wanted, out var one) ? new(true, "", JsonSerializer.Serialize(one.Row(), CleanTextConverter.Web)) : new(false, "Diesen Lauf kennt der Agent nicht mehr. Wahrscheinlich ist er neu gestartet.");
        if (!role.Here()) return new(false, $"„{role.Service.Title}“ gibt es auf diesem Gerät nicht mehr.");
        try
        {
            var json = (await SharedAsync(role, TimeSpan.Zero)).Json;
            Platform.Inventory.SystemInventory.Fresh?.Invoke(role.Service.Kind, json);
            return new(true, "", json);
        }
        catch (InvalidOperationException ex) { return new(false, ex.Message); }
    }

    /// <summary>Für das Inventar.</summary>
    public static AgentActionResult Collect(IRoleService role)
    {
        try { return new(true, "", SharedAsync(role, Recent).GetAwaiter().GetResult().Json); }
        catch (InvalidOperationException ex) { return new(false, ex.Message); }
    }

    /// <summary>So lange gilt ein Stand für das Inventar als frisch: Nach der Installation oder nach „Live abfragen“ laufen oft mehrere Inventare kurz hintereinander.</summary>
    internal static readonly TimeSpan Recent = TimeSpan.FromSeconds(30);
    internal sealed record Reading(string Json, DateTimeOffset At);
    private static readonly ConcurrentDictionary<string, Task<Reading>> Readings = new();

    /// <summary>Liest einen Dienst nie zweimal gleichzeitig (ab 0.106.0). Wer dazukommt, bekommt den Stand, der gerade gelesen wird.</summary>
    /// <param name="recent">So alt darf ein fertiger Stand sein, null Sekunden = immer neu lesen.</param>
    internal static async Task<Reading> SharedAsync(IRoleService role, TimeSpan recent)
    {
        while (true)
        {
            var known = Readings.GetValueOrDefault(role.Service.Key);
            if (known is { IsCompleted: false } || known is { IsCompletedSuccessfully: true } && DateTimeOffset.UtcNow - known.Result.At < recent) return await known;
            var mine = new TaskCompletionSource<Reading>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (known is null ? !Readings.TryAdd(role.Service.Key, mine.Task) : !Readings.TryUpdate(role.Service.Key, mine.Task, known)) continue;
            try
            {
                var clock = Stopwatch.StartNew();
                var state = await ReadAsync(role);
                Log?.Invoke(LogLevel.Debug, $"{role.Service.Title} gelesen in {clock.Elapsed.TotalSeconds:0.0} s: {string.Join(", ", state.Tables.Select(t => $"{t.Key} {t.Value.Count}"))}");
                foreach (var (what, why) in state.Errors ?? []) Log?.Invoke(LogLevel.Information, $"{role.Service.Title}, {what}: {why}");
                mine.SetResult(new(Write(state), DateTimeOffset.UtcNow));
            }
            catch (Exception ex) { Forget(role, mine.Task); mine.SetException(ex); }
            return await mine.Task;
        }
    }

    /// <summary>Nach einer Änderung gilt der gelesene Stand nicht mehr, auch einer, der gerade noch gelesen wird.</summary>
    private static void Changed(IRoleService role) => Readings.TryRemove(role.Service.Key, out _);
    private static void Forget(IRoleService role, Task<Reading> reading) => Readings.TryRemove(new KeyValuePair<string, Task<Reading>>(role.Service.Key, reading));

    private static async Task<ServiceStateDto> ReadAsync(IRoleService role) => Complete(role, await role.ReadAsync());

    /// <summary>Windows-Dienste und laufende Aufträge gehören zu jedem Stand.</summary>
    private static ServiceStateDto Complete(IRoleService role, ServiceStateDto state)
    {
        if (role.Service.Services.Count > 0 && !state.Tables.ContainsKey(ServerServices.ServiceTable.Key))
            try { state.Tables[ServerServices.ServiceTable.Key] = ServiceRows(role.Service, ServiceActions.Collect() ?? []); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { Log?.Invoke(LogLevel.Information, $"{role.Service.Title}: Windows-Dienste nicht gelesen ({ex.Message})"); }
        var runs = Runs.Values.Where(r => r.Service == role.Service.Key).OrderByDescending(r => r.Start).Take(MaxRuns).Select(r => r.Row()).ToList();
        if (runs.Count > 0) state.Tables[ServerServices.RunTable.Key] = [.. runs, .. state.Tables.GetValueOrDefault(ServerServices.RunTable.Key) ?? []];
        return state;
    }

    internal static List<Dictionary<string, object?>> ServiceRows(ServerService service, IReadOnlyList<ServiceDto> all)
    {
        var rows = new List<Dictionary<string, object?>>();
        foreach (var wanted in service.Services)
            foreach (var s in all.Where(s => wanted.Key.EndsWith('*') ? s.Name.StartsWith(wanted.Key[..^1], StringComparison.OrdinalIgnoreCase) : s.Name.Equals(wanted.Key, StringComparison.OrdinalIgnoreCase)))
            {
                var running = s.Status == "running";
                rows.Add(new()
                {
                    ["id"] = s.Name, ["title"] = wanted.Key.EndsWith('*') && s.DisplayName.Length > 0 ? s.DisplayName : wanted.Title, ["name"] = s.Name, ["run"] = running ? 1L : 0L,
                    ["state"] = s.Status switch { "running" => "Läuft", "stopped" => "Gestoppt", "starting" => "Startet", "stopping" => "Stoppt", "paused" => "Angehalten", _ => s.Status },
                    ["start"] = s.StartType switch { "auto" => "Automatisch", "delayed" => "Automatisch (verzögert)", "manual" => "Manuell", "disabled" => "Deaktiviert", _ => s.StartType },
                    ["tone"] = running ? "ok" : s.StartType is "auto" or "delayed" ? "bad" : "info",
                });
            }
        return rows;
    }

    /// <summary>Kürzt die längsten Tabellen, bis alles hineinpasst, und merkt sich, wie viele Zeilen es waren.</summary>
    internal static string Write(ServiceStateDto state, int max = ServerServices.MaxChars)
    {
        var cut = state.Cut is null ? new Dictionary<string, int>() : new(state.Cut);
        while (true)
        {
            var json = JsonSerializer.Serialize(state with { Cut = cut.Count > 0 ? cut : null }, CleanTextConverter.Web);
            if (json.Length <= max || state.Tables.Count == 0) return json;
            var (name, rows) = state.Tables.MaxBy(t => t.Value.Count);
            if (rows.Count < 2) return json;
            cut.TryAdd(name, rows.Count);
            // Gleich ungefähr auf die passende Länge, sonst dauert das Herantasten bei großen Zonen.
            state.Tables[name] = rows[..Math.Max(1, (int)Math.Min(rows.Count * 0.9, (long)rows.Count * max / json.Length))];
        }
    }

    public static async Task<AgentActionResult> RunAsync(IReadOnlyDictionary<string, string> args, string by)
    {
        if (Find(args.GetValueOrDefault("service")) is not { } role) return new(false, "Diesen Dienst kennt der Agent nicht.");
        if (role.Service.Op(args.GetValueOrDefault("op")) is not { } op) return new(false, "Diese Aktion kennt der Agent nicht.");
        if (!ServiceRules.TryRead(args.GetValueOrDefault("ids"), args.GetValueOrDefault("values"), out var ids, out var values)) return new(false, "Der Auftrag ist unvollständig.");
        if (ServiceRules.Check(op, ids, values, out var clean) is { } wrong) return new(false, wrong);
        if (!role.Here()) return new(false, $"„{role.Service.Title}“ gibt es auf diesem Gerät nicht mehr.");
        try
        {
            if (ServerServices.ServiceOps.Contains(op)) return await ControlAsync(role, op, ids[0], by);
            var order = new RoleOrder(op, ids, clean, by);
            if (op.Long) return await StartAsync(role, order);
            var result = await role.RunAsync(order);
            return Answer(role, op, ids, result, op.Query ? null : result.State is { } now ? Complete(role, now) : await LaterAsync(role));
        }
        catch (InvalidOperationException ex) { return new(false, ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or System.ComponentModel.Win32Exception) { return new(false, ex.Message); }
        finally { if (!op.Query) Changed(role); }
    }

    /// <summary>Die Änderung ist schon geschehen. Lässt sich der Stand danach nicht lesen, bleibt der alte bis zum nächsten Inventar.</summary>
    private static async Task<ServiceStateDto?> LaterAsync(IRoleService role)
    {
        try { return await ReadAsync(role); }
        catch (InvalidOperationException ex) { Log?.Invoke(LogLevel.Information, $"{role.Service.Title}: Stand nach der Änderung nicht gelesen ({ex.Message})"); return null; }
    }

    internal static AgentActionResult Answer(IRoleService role, ServiceOp op, IReadOnlyList<string> ids, RoleResult result, ServiceStateDto? state)
    {
        var failed = result.Failed is { Count: > 0 } f ? f : null;
        var ok = failed is null || failed.Count < ids.Count;
        var message = failed is null ? result.Message ?? "Erledigt."
            : ids.Count <= 1 ? failed.Values.First()
            : ok ? $"{ids.Count - failed.Count} erledigt, bei {failed.Count} ging es nicht: {string.Join(" ", failed.Values.Distinct().Take(3))}"
            : $"Es ging bei keinem Eintrag: {string.Join(" ", failed.Values.Distinct().Take(3))}";
        string? json = null;
        if (state is not null)
        {
            json = Write(state);
            Platform.Inventory.SystemInventory.Fresh?.Invoke(role.Service.Kind, json);
            state = JsonSerializer.Deserialize<ServiceStateDto>(json, JsonSerializerOptions.Web);
        }
        return new(ok, message, JsonSerializer.Serialize(new ServiceReplyDto(state, result.Facts, result.Rows, failed), CleanTextConverter.Web));
    }

    private static async Task<AgentActionResult> ControlAsync(IRoleService role, ServiceOp op, string name, string by)
    {
        // Nur Dienste, die zu dieser Rolle gehören.
        if (ServiceRows(role.Service, ServiceActions.Collect() ?? []).All(r => (string)r["id"]! != name)) return new(false, "Diesen Windows-Dienst gibt es hier nicht.");
        var result = await ServiceActions.ControlAsync(new Dictionary<string, string> { ["name"] = name, ["op"] = op.Key["service.".Length..] }, by);
        if (!result.Ok) return result;
        return Answer(role, op, [name], new(result.Message), await LaterAsync(role));
    }

    // ---- Lange Aufträge ----
    private const int MaxRuns = 20;
    private static readonly ConcurrentDictionary<string, Run> Runs = new();

    private sealed class Run(string service, string title, string instance)
    {
        public string Service => service;
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public DateTimeOffset Start { get; } = DateTimeOffset.UtcNow;
        public DateTimeOffset? End { get; set; }
        public bool Ok { get; set; }
        public string Message { get; set; } = "";
        public Dictionary<string, object?> Row() => new()
        {
            ["id"] = Id, ["title"] = title, ["instance"] = instance.Length > 0 ? instance : null, ["start"] = Start.ToUnixTimeMilliseconds(), ["end"] = End?.ToUnixTimeMilliseconds(), ["message"] = Message.Length > 0 ? Message : null,
            ["run"] = End is null ? 1L : 0L, ["state"] = End is null ? "Läuft" : Ok ? "Fertig" : "Fehlgeschlagen", ["tone"] = End is null ? "info" : Ok ? "ok" : "bad",
        };
    }

    private static async Task<AgentActionResult> StartAsync(IRoleService role, RoleOrder order)
    {
        var title = order.Op.Title.TrimEnd(' ', '…');
        if (Runs.Values.FirstOrDefault(r => r.Service == role.Service.Key && r.End is null) is not null) return new(false, "Hier läuft noch ein anderer langer Auftrag. Bitte warten, bis er fertig ist.");
        var run = new Run(role.Service.Key, title, order.Values.GetValueOrDefault("instance") ?? "");
        Runs[run.Id] = run;
        foreach (var old in Runs.Values.Where(r => r.End is not null).OrderByDescending(r => r.Start).Skip(100)) Runs.TryRemove(old.Id, out _);
        var work = Task.Run(async () =>
        {
            RoleResult? result = null;
            try
            {
                result = await role.RunAsync(order);
                run.Ok = result.Failed is not { Count: > 0 };
                run.Message = run.Ok ? result.Message ?? "" : string.Join(" ", result.Failed!.Values.Distinct().Take(3));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { (run.Ok, run.Message) = (false, ex.Message); }
            run.End = DateTimeOffset.UtcNow;
            Changed(role);
            Log?.Invoke(run.Ok ? LogLevel.Information : LogLevel.Warning, $"{role.Service.Title}, {title} von {order.By}: {(run.Ok ? "fertig" : "fehlgeschlagen")} nach {Spoken.Time(run.End.Value - run.Start)}. {run.Message}");
            return result;
        });
        if (await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(ServerServices.LongSeconds))) == work)
            return !run.Ok && work.Result?.Failed is null ? new(false, run.Message) : Answer(role, order.Op, order.Ids, work.Result!, work.Result!.State is { } now ? Complete(role, now) : await LaterAsync(role));
        // Den vollen Stand liest die Seite nach, hier zählt nur, dass es losgegangen ist.
        return new(true, $"„{title}“ läuft weiter. Unter „Läufe“ siehst du, wann es fertig ist.", JsonSerializer.Serialize(new ServiceReplyDto(Facts: new() { ["run"] = run.Id }), CleanTextConverter.Web));
    }
}
