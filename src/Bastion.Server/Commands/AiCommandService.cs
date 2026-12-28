using System.Security.Cryptography;
using System.Text;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Commands;

/// <summary>Angaben aus dem Fenster „KI-Befehl“ oder aus der API.</summary>
public sealed record AiCommandInput(string? Name, string? Description, string? WindowsShell, string? Windows, string? Linux, string? Mac, bool Changes, int? Seconds, bool AiAllowed);

/// <summary>Ein Skript, das gleich auf einem Gerät laufen soll. Rechte und Gerät sind geprüft.</summary>
public sealed record ScriptOrder(AgentEntity Agent, Guid? Command, string Name, string Shell, string Script, bool Changes, int Seconds)
{
    /// <summary>Ändert jemand den Befehl nach dem Plan, passt der Stempel nicht mehr.</summary>
    public string Stamp { get; } = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{Shell}\n{Changes}\n{Seconds}\n{Script}")))[..16];
}

/// <summary>
/// KI-Befehle (ab 0.96.0). Was ein KI-Programm darf, entscheidet sich hier: Kommt der Aufruf mit einem API-Key oder über den MCP-Server, gibt es nur freigegebene Befehle,
/// und die Freigabe selbst lässt sich so weder setzen noch behalten.
/// </summary>
public sealed class AiCommandService(BastionDbContext db, UserAccess userAccess, RemoteGate gate, AgentActionService actions, AgentConnectionTracker tracker, AuditLog audit, CommandSignals signals, TimeProvider time)
{
    public const int MaxName = 100, MaxDescription = 500, MaxOpen = 20;
    /// <summary>Länger wartet kein Aufruf auf die Ausgabe, sonst gibt das KI-Programm von sich aus auf.</summary>
    public const int MaxWait = 45;
    public const string Missing = "Den KI-Befehl gibt es nicht mehr.", NotReleased = "Diesen KI-Befehl gibt es nicht, oder er ist nicht für die KI freigegeben. Die KI-Freigabe setzt der Benutzer in Bastion auf der Seite „KI-Befehle“.";
    public const string NoDevice = "Das Gerät gibt es nicht, oder dir fehlt dafür das Recht.";

    /// <summary>Kommt der Aufruf über die API oder den MCP-Server?</summary>
    public bool ByKey => userAccess.ApiKeyId is not null;
    public IQueryable<AiCommandEntity> Visible => ByKey ? db.AiCommands.Where(c => c.AiAllowed) : db.AiCommands;
    public string Unknown => ByKey ? NotReleased : Missing;

    /// <summary>Das passende Skript für dieses Gerät, null = keins.</summary>
    public static (string Shell, string Script)? For(AiCommandEntity c, string platform) => platform switch
    {
        "windows" when c.WindowsScript.Length > 0 => (c.WindowsShell, c.WindowsScript),
        "linux" when c.LinuxScript.Length > 0 => (ScriptShells.Bash, c.LinuxScript),
        "macos" when c.MacScript.Length > 0 => (ScriptShells.Bash, c.MacScript),
        _ => null,
    };

    /// <summary>Kann der Agent auf diesem Gerät Skripte ausführen? null = ja, sonst der Grund.</summary>
    public static string? Unable(AgentEntity agent)
        => agent.OsPlatform is not ("windows" or "linux" or "macos") || !SmallAgents.Can(agent, AgentActions.ScriptRun) ? "Auf diesem Gerät kann der Agent keine Skripte ausführen."
            : !AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.ScriptsMinVersion) ? $"KI-Befehle brauchen Agent {AgentFeatures.ScriptsMinVersion} oder neuer, installiert ist {agent.AgentVersion}." : null;

    // ---- Verwalten ----
    private static string Script(string? text) => CleanText.Of(text ?? "")!.ReplaceLineEndings("\n").Trim('\n', ' ', '\t');

    /// <summary>Räumt die Angaben auf und prüft sie, auch für eine Vorlage.</summary>
    public static (AiCommandInput? Clean, string? Problem) Check(AiCommandInput input)
    {
        var name = (input.Name ?? "").Trim();
        var (windows, linux, mac) = (Script(input.Windows), Script(input.Linux), Script(input.Mac));
        if (name.Length is 0 or > MaxName) return (null, $"Der Name braucht 1 bis {MaxName} Zeichen.");
        if ((input.Description ?? "").Trim().Length > MaxDescription) return (null, $"Die Beschreibung darf höchstens {MaxDescription} Zeichen haben.");
        if (windows.Length + linux.Length + mac.Length == 0) return (null, "Für mindestens ein Betriebssystem braucht es ein Skript.");
        if (new[] { windows, linux, mac }.Any(s => s.Length > ScriptResultDto.MaxScript)) return (null, $"Ein Skript darf höchstens {ScriptResultDto.MaxScript} Zeichen haben.");
        var seconds = input.Seconds ?? ScriptResultDto.DefaultSeconds;
        if (seconds is < 1 or > ScriptResultDto.MaxSeconds) return (null, $"Die Höchstdauer muss zwischen 1 und {ScriptResultDto.MaxSeconds} Sekunden liegen.");
        if (input.WindowsShell is not (null or "" or ScriptShells.PowerShell or ScriptShells.Cmd)) return (null, "Unter Windows geht „powershell“ oder „cmd“.");
        return (new(name, (input.Description ?? "").Trim(), input.WindowsShell == ScriptShells.Cmd ? ScriptShells.Cmd : ScriptShells.PowerShell, windows, linux, mac, input.Changes, seconds, input.AiAllowed), null);
    }

    /// <param name="id">null = neu.</param>
    public async Task<(AiCommandEntity? Command, string? Problem)> SaveAsync(Guid? id, AiCommandInput input, CancellationToken ct)
    {
        var (clean, problem) = Check(input);
        if (clean is null) return (null, problem);
        var name = clean.Name!;
        if (await db.AiCommands.AnyAsync(c => c.Id != id && c.Name.ToLower() == name.ToLower(), ct)) return (null, $"Einen KI-Befehl „{name}“ gibt es schon.");

        var now = time.GetUtcNow();
        AiCommandEntity? command;
        if (id is null) db.AiCommands.Add(command = new() { Id = Guid.NewGuid(), CreatedUtc = now, CreatedBy = audit.Actor });
        else if ((command = await Visible.FirstOrDefaultAsync(c => c.Id == id, ct)) is null) return (null, Unknown);
        var released = command.AiAllowed;
        (command.Name, command.Description) = (name, clean.Description!);
        (command.WindowsShell, command.WindowsScript, command.LinuxScript, command.MacScript) = (clean.WindowsShell!, clean.Windows!, clean.Linux!, clean.Mac!);
        (command.Changes, command.Seconds) = (clean.Changes, clean.Seconds!.Value);
        // Was ein KI-Programm geschrieben hat, gibt erst wieder ein Mensch frei.
        command.AiAllowed = !ByKey && input.AiAllowed;
        (command.UpdatedUtc, command.UpdatedBy) = (now, audit.Actor);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(id is null ? "aicommand.create" : "aicommand.update", TargetOf(command), released && !command.AiAllowed ? "Die KI-Freigabe ist jetzt aus" : command.AiAllowed && !released ? "Mit KI-Freigabe" : "", ct);
        return (command, null);
    }

    private static AuditTarget TargetOf(AiCommandEntity c) => new("aicommand", c.Name) { Id = c.Id };

    /// <summary>Nur aus der Oberfläche, siehe die Seite.</summary>
    public async Task<int> ReleaseAsync(IReadOnlyCollection<Guid> ids, bool on, CancellationToken ct)
    {
        if (ByKey) return 0;
        var commands = await db.AiCommands.Where(c => ids.Contains(c.Id) && c.AiAllowed != on).ToListAsync(ct);
        foreach (var c in commands) (c.AiAllowed, c.UpdatedUtc, c.UpdatedBy) = (on, time.GetUtcNow(), audit.Actor);
        await db.SaveChangesAsync(ct);
        foreach (var c in commands) await audit.WriteAsync(on ? "aicommand.release" : "aicommand.lock", TargetOf(c), on ? c.Changes ? "Ändert etwas" : "Nur lesen" : "", ct);
        return commands.Count;
    }

    public async Task<List<AiCommandEntity>> DeleteAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var commands = await Visible.Where(c => ids.Contains(c.Id)).ToListAsync(ct);
        db.AiCommands.RemoveRange(commands);
        await db.SaveChangesAsync(ct);
        foreach (var c in commands) await audit.WriteAsync("aicommand.delete", TargetOf(c), ct: ct);
        return commands;
    }

    // ---- Ausführen ----
    public async Task<IQueryable<AgentEntity>> DevicesAsync(CancellationToken ct, string permission = Permissions.CommandsView)
        => UserAccess.FilterDevices(db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null), await userAccess.GetAsync(ct), permission);

    private async Task<(AgentEntity? Agent, string? Problem)> DeviceAsync(Guid id, string permission, CancellationToken ct)
    {
        if (await (await DevicesAsync(ct, permission)).FirstOrDefaultAsync(a => a.Id == id, ct) is not { } agent) return (null, NoDevice);
        if (Unable(agent) is { } unable) return (null, unable);
        // Wer an einem Gerät das Terminal sperrt, will dort auch keine Skripte.
        if (await gate.DenyAsync(agent, ct, RemoteFunctions.Shell) is { } locked) return (null, locked);
        return tracker.IsConnected(id) ? (agent, null) : (null, AgentActionService.Offline);
    }

    /// <summary>Prüft alles, was sich vor dem Start prüfen lässt.</summary>
    public async Task<(ScriptOrder? Order, string? Problem)> CommandAsync(Guid device, Guid command, CancellationToken ct)
    {
        if (await Visible.AsNoTracking().FirstOrDefaultAsync(c => c.Id == command, ct) is not { } c) return (null, Unknown);
        var (agent, problem) = await DeviceAsync(device, Permissions.CommandsRunStart, ct);
        if (agent is null) return (null, problem);
        return For(c, agent.OsPlatform) is var (shell, script) ? (new(agent, c.Id, c.Name, shell, script, c.Changes, c.Seconds), null) : (null, $"„{c.Name}“ hat kein Skript für das Betriebssystem dieses Geräts.");
    }

    public async Task<(ScriptOrder? Order, string? Problem)> ScriptAsync(Guid device, string? title, string? shell, string? script, int? seconds, CancellationToken ct)
    {
        var (agent, problem) = await DeviceAsync(device, Permissions.CommandsScript, ct);
        if (agent is null) return (null, problem);
        var windows = agent.OsPlatform == "windows";
        if (string.IsNullOrEmpty(shell)) shell = windows ? ScriptShells.PowerShell : ScriptShells.Bash;
        if (windows ? shell is not (ScriptShells.PowerShell or ScriptShells.Cmd) : shell != ScriptShells.Bash) return (null, windows ? "Unter Windows geht „powershell“ oder „cmd“." : "Unter Linux und macOS geht nur „bash“.");
        var text = Script(script);
        if (text.Length is 0 or > ScriptResultDto.MaxScript) return (null, $"Das Skript braucht 1 bis {ScriptResultDto.MaxScript} Zeichen.");
        if (seconds is < 1 or > ScriptResultDto.MaxSeconds) return (null, $"Die Höchstdauer muss zwischen 1 und {ScriptResultDto.MaxSeconds} Sekunden liegen.");
        title = (CleanText.Of(title) ?? "").Trim();
        return (new(agent, null, title.Length == 0 ? "Eigenes Skript" : title.Length > MaxName ? title[..MaxName] : title, shell, text, true, seconds ?? ScriptResultDto.DefaultSeconds), null);
    }

    public async Task<(AiCommandRunEntity? Run, string? Problem)> StartAsync(ScriptOrder order, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (await db.AiCommandRuns.CountAsync(r => r.AgentId == order.Agent.Id && r.FinishedUtc == null && r.StartedUtc > now.AddHours(-2), ct) >= MaxOpen) return (null, "Auf diesem Gerät laufen schon zu viele Skripte. Warte, bis sie fertig sind.");
        var run = new AiCommandRunEntity
        {
            Id = Guid.NewGuid(), CommandId = order.Command, AgentId = order.Agent.Id, Name = order.Name, Shell = order.Shell, Script = order.Script, Changes = order.Changes, ByKey = ByKey,
            Actor = audit.Actor.Length > 64 ? audit.Actor[..64] : audit.Actor, Seconds = order.Seconds, StartedUtc = now,
        };
        db.AiCommandRuns.Add(run);
        // Vor dem Auftrag ans Gerät: Ein kurzes Skript ist fertig, bevor die Antwort hier ankommt.
        await db.SaveChangesAsync(CancellationToken.None);
        var action = order.Command is null ? "command.script" : order.Changes ? "command.change" : "command.run";
        await audit.WriteAsync(action, order.Agent, order.Name, CancellationToken.None, jobId: run.Id.ToString());
        var answer = await actions.RunAsync(order.Agent.Id, AgentActions.ScriptRun, new Dictionary<string, string>
        {
            ["id"] = run.Id.ToString(), ["shell"] = order.Shell, ["script"] = order.Script, ["limit"] = order.Seconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
        }, audit.Actor, CancellationToken.None);
        if (answer.Ok) return (run, null);
        await FinishAsync(db, audit, signals, order.Agent.Id, new(run.Id, null, "", "", answer.Message, 0), time.GetUtcNow());
        return (null, answer.Message);
    }

    /// <summary>Der Agent meldet, was herauskam.</summary>
    public static async Task FinishAsync(BastionDbContext db, AuditLog audit, CommandSignals signals, Guid agent, ScriptResultDto result, DateTimeOffset now)
    {
        if (await db.AiCommandRuns.FirstOrDefaultAsync(r => r.Id == result.Id && r.AgentId == agent && r.FinishedUtc == null) is not { } run) return;
        static string Clip(string? text, int max) => (text ??= "").Length > max ? text[..max] : text;
        (run.FinishedUtc, run.ExitCode, run.Milliseconds, run.TimedOut) = (now, result.ExitCode, Math.Max(0, result.Milliseconds), result.TimedOut);
        (run.Output, run.Errors) = (Clip(result.Output, ScriptResultDto.MaxOutput), Clip(result.Errors, ScriptResultDto.MaxErrors));
        run.Truncated = result.Truncated || result.Output?.Length > ScriptResultDto.MaxOutput || result.Errors?.Length > ScriptResultDto.MaxErrors;
        run.Problem = string.IsNullOrWhiteSpace(result.Problem) ? null : Clip(result.Problem.Trim(), 1000);
        await db.SaveChangesAsync(CancellationToken.None);
        db.Entry(run).State = EntityState.Detached;
        await audit.CompleteJobAsync(agent, run.Id.ToString(), run.Problem is null && run.ExitCode is 0, run.Problem ?? $"Das Skript endete mit Code {run.ExitCode}.");
        signals.Finished(run.Id);
    }

    /// <summary>Ausführungen, die der Aufrufer sehen darf. Ein KI-Programm sieht nur, was über die API oder den MCP-Server lief.</summary>
    public async Task<IQueryable<AiCommandRunEntity>> RunsAsync(CancellationToken ct)
    {
        var (devices, keyOnly) = ((await DevicesAsync(ct)).Select(a => a.Id), ByKey);
        return db.AiCommandRuns.AsNoTracking().Where(r => devices.Contains(r.AgentId) && (!keyOnly || r.ByKey));
    }

    /// <summary>Wartet, bis die Ausgabe da ist, höchstens <paramref name="seconds"/>.</summary>
    public async Task<AiCommandRunEntity?> WaitAsync(Guid id, int? seconds, CancellationToken ct)
    {
        using var waiter = signals.Wait(id);
        var runs = await RunsAsync(ct);
        var run = await runs.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (run is not { FinishedUtc: null } || seconds is <= 0) return run;
        await Task.WhenAny(waiter.Done, Task.Delay(TimeSpan.FromSeconds(Math.Min(seconds ?? MaxWait, MaxWait)), ct));
        ct.ThrowIfCancellationRequested();
        return await runs.FirstOrDefaultAsync(r => r.Id == id, ct);
    }

    /// <summary>running, ok, error (Code ungleich 0), failed (lief nicht oder nicht zu Ende) oder lost (das Gerät hat sich nicht mehr gemeldet).</summary>
    public static string StateOf(AiCommandRunEntity run, DateTimeOffset now)
        => run.FinishedUtc is not null ? run.Problem is not null ? "failed" : run.ExitCode is 0 ? "ok" : "error" : now > run.StartedUtc.AddSeconds(run.Seconds).AddMinutes(5) ? "lost" : "running";
}
