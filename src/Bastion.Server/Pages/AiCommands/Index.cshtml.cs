using Bastion.Server.Agents;
using Bastion.Server.Commands;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Templates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.AiCommands;

/// <summary>
/// KI-Befehle (ab 0.96.0): die Liste und alles, was die Fenster am Gerät und in der Shell, die API und der MCP-Server davon brauchen.
/// Was ein KI-Programm sieht und darf, entscheidet <see cref="AiCommandService"/>.
/// </summary>
[RequirePermission(Permissions.CommandsView)]
public sealed class IndexModel(BastionDbContext db, UserAccess userAccess, AiCommandService commands, TemplateStore templates, TimeProvider time) : PageModel
{
    /// <param name="Shell">Womit das Windows-Skript läuft.</param>
    public sealed record Row(Guid Id, string Name, [property: AsIs] string Description, bool AiAllowed, bool Changes, int Seconds, [property: AsIs] string WindowsShell, [property: AsIs] string Windows, [property: AsIs] string Linux, [property: AsIs] string Mac, DateTimeOffset UpdatedUtc, [property: AsIs] string UpdatedBy)
    {
        public static Row Of(AiCommandEntity c) => new(c.Id, c.Name, c.Description, c.AiAllowed, c.Changes, c.Seconds, c.WindowsShell, c.WindowsScript, c.LinuxScript, c.MacScript, c.UpdatedUtc, c.UpdatedBy);
        public IEnumerable<(string Key, string Label)> Platforms => new[] { ("windows", "Windows", Windows), ("linux", "Linux", Linux), ("macos", "macOS", Mac) }.Where(p => p.Item3.Length > 0).Select(p => (p.Item1, p.Item2));
    }

    /// <summary>Ein Befehl, der auf ein bestimmtes Gerät passt.</summary>
    public sealed record Fitting(Guid Id, string Name, [property: AsIs] string Description, bool Changes, bool AiAllowed, int Seconds, string Shell, [property: AsIs] string Script);

    /// <summary>Stand und Ausgabe einer Ausführung.</summary>
    /// <param name="Length">Länge der ganzen Ausgabe. Über die API kommt sie in Teilen.</param>
    /// <param name="Script">Nur in der Oberfläche.</param>
    public sealed record Shown(bool Ok, Guid Id, string Name, Guid Device, string Hostname, Guid? Command, string Shell, bool Changes, [property: AsIs] string By, DateTimeOffset StartedUtc, string State, string? Hint,
        int? ExitCode, string? Problem, bool TimedOut, double Seconds, [property: AsIs] string Output, [property: AsIs] string Errors, bool Truncated, int Length, [property: AsIs] string? Script);

    private sealed record Template(string Key, string Name, [property: AsIs] string Description, bool Changes, IEnumerable<string> Platforms, string WindowsShell, [property: AsIs] string Windows, [property: AsIs] string Linux, [property: AsIs] string Mac, int Seconds, bool BuiltIn, bool Changed, bool Gone, bool Known);
    private IReadOnlyList<(TemplateInfo Info, AiCommandInput Input)> _templates = [];

    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public bool CanManage { get; private set; }

    private static JsonResult Answer(bool ok, string message, object? extra = null) => new(new { ok, message, extra });
    private async Task<bool> MayAsync(string right, CancellationToken ct) => (await userAccess.GetAsync(ct)).HasGlobal(right);

    public async Task OnGetAsync(CancellationToken ct)
    {
        CanManage = await MayAsync(Permissions.Any.CommandsManage, ct);
        Rows = [.. (await commands.Visible.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct)).Select(Row.Of)];
        if (CanManage) _templates = await templates.CommandsAsync(ct, gone: true);
    }

    public async Task<IActionResult> OnGetCommandAsync(Guid id, CancellationToken ct)
        => await commands.Visible.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) is { } c ? new JsonResult(Row.Of(c)) : NotFound();

    /// <summary>Alle Befehle, die auf dieses Gerät passen, und ob dort gerade etwas laufen kann.</summary>
    public async Task<IActionResult> OnGetDeviceAsync(Guid agent, CancellationToken ct)
    {
        if (await (await commands.DevicesAsync(ct)).FirstOrDefaultAsync(a => a.Id == agent, ct) is not { } device) return NotFound();
        var list = (await commands.Visible.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct)).Select(c => (Command: c, Own: AiCommandService.For(c, device.OsPlatform))).Where(c => c.Own is not null)
            .Select(c => new Fitting(c.Command.Id, c.Command.Name, c.Command.Description, c.Command.Changes, c.Command.AiAllowed, c.Command.Seconds, c.Own!.Value.Shell, c.Own.Value.Script));
        return new JsonResult(new { ok = true, problem = AiCommandService.Unable(device), commands = list });
    }

    // ---- Verwalten ----
    public async Task<IActionResult> OnPostCreateAsync(string? name, string? description, string? windowsShell, string? windows, string? linux, string? mac, bool? changes, int? seconds, bool aiAllowed, CancellationToken ct)
        => await SaveAsync(null, new(name, description, windowsShell, windows, linux, mac, changes ?? true, seconds, aiAllowed), ct);

    public async Task<IActionResult> OnPostSaveAsync(Guid id, string? name, string? description, string? windowsShell, string? windows, string? linux, string? mac, bool? changes, int? seconds, bool aiAllowed, CancellationToken ct)
        => await SaveAsync(id, new(name, description, windowsShell, windows, linux, mac, changes ?? true, seconds, aiAllowed), ct);

    private async Task<IActionResult> SaveAsync(Guid? id, AiCommandInput input, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.CommandsManageEdit, ct)) return Forbid();
        var (command, problem) = await commands.SaveAsync(id, input, ct);
        if (command is null) return Answer(false, problem!);
        return Answer(true, !commands.ByKey ? "Gespeichert." : "Gespeichert, aber nicht für die KI freigegeben. Das kann nur der Benutzer in Bastion auf der Seite „KI-Befehle“.", new { id = command.Id });
    }

    /// <summary>Die KI-Freigabe setzt nur ein Mensch. Über die API gibt es diesen Handler nicht, und der Dienst prüft es noch einmal.</summary>
    public async Task<IActionResult> OnPostReleaseAsync(string? ids, bool on, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.CommandsManageShare, ct) || commands.ByKey) return Forbid();
        await commands.ReleaseAsync(Assignments.IndexModel.ParseIds(ids), on, ct);
        return Answer(true, on ? "Für die KI freigegeben." : "Die KI-Freigabe ist aus.");
    }

    public async Task<IActionResult> OnPostDeleteAsync(string? ids, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.CommandsManageDelete, ct)) return Forbid();
        var gone = await commands.DeleteAsync(Assignments.IndexModel.ParseIds(ids), ct);
        return gone.Count == 0 ? Answer(false, commands.Unknown) : Answer(true, gone.Count == 1 ? $"„{gone[0].Name}“ gelöscht." : $"{gone.Count} KI-Befehle gelöscht.");
    }

    /// <summary>Übernimmt Vorlagen als Befehle. Was es unter dem Namen schon gibt, bleibt.</summary>
    public async Task<IActionResult> OnPostTemplatesAsync(string? keys, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.CommandsManageEdit, ct)) return Forbid();
        var wanted = (keys ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var added = 0;
        var chosen = (await templates.CommandsAsync(ct)).Where(t => wanted.Contains(t.Info.Key)).ToList();
        if (chosen.Count == 0) return Answer(false, "Die Vorlage gibt es nicht mehr.");
        string? problem = null;
        foreach (var t in chosen)
        {
            var (command, wrong) = await commands.SaveAsync(null, t.Input, ct);
            if (command is null) problem ??= wrong; else added++;
        }
        return added == 0 ? Answer(false, problem!) : Answer(true, added == 1 ? "Ein KI-Befehl angelegt." : $"{added} KI-Befehle angelegt.");
    }

    // ---- Ausführen ----
    /// <param name="wait">So viele Sekunden auf die Ausgabe warten, höchstens <see cref="AiCommandService.MaxWait"/>.</param>
    public async Task<IActionResult> OnPostRunAsync(Guid agent, Guid command, int? wait, CancellationToken ct)
    {
        var (order, problem) = await commands.CommandAsync(agent, command, ct);
        if (order is null) return Answer(false, problem!);
        var guard = CommandGuard.Of(HttpContext);
        // Hat jemand den Befehl nach dem Plan geändert, läuft er nicht.
        if (guard is not null && guard.Stamp != order.Stamp) return Answer(false, "Der KI-Befehl wurde inzwischen geändert. Es ist nichts passiert.");
        // Über die REST-API kann niemand zustimmen, und der Schalter „Änderungen ohne Plan“ gilt nur im MCP-Server. Der setzt „Confirmed“.
        if (commands.ByKey && order.Changes && guard is not { Confirmed: true }) return Answer(false, "Dieser KI-Befehl ändert etwas. Er läuft nur nach einem Plan im MCP-Server, dem der Benutzer zugestimmt hat.");
        return await StartAsync(order, wait, ct);
    }

    /// <summary>Eigenes Skript eines KI-Programms. Es läuft nur über den MCP-Server: aus einem Plan, dem der Benutzer zugestimmt hat, oder wenn der Zugang ohne Plan ändern darf. In der Oberfläche gibt es dafür die Shell.</summary>
    public async Task<IActionResult> OnPostScriptAsync(Guid agent, string? title, string? script, string? shell, int? seconds, int? wait, CancellationToken ct)
    {
        var (order, problem) = await commands.ScriptAsync(agent, title, shell, script, seconds, ct);
        if (order is null) return Answer(false, problem!);
        return CommandGuard.Of(HttpContext) is { Confirmed: true } guard && guard.Stamp == order.Stamp ? await StartAsync(order, wait, ct) : Answer(false, "Ein eigenes Skript läuft nur nach einem Plan, dem der Benutzer zugestimmt hat.");
    }

    private async Task<IActionResult> StartAsync(ScriptOrder order, int? wait, CancellationToken ct)
    {
        var (run, problem) = await commands.StartAsync(order, ct);
        if (run is null) return Answer(false, problem!);
        return await commands.WaitAsync(run.Id, wait, ct) is { } now ? new JsonResult(Show(now, order.Agent.Hostname, 0)) : Answer(false, AiCommandService.NoDevice);
    }

    /// <summary>Stand und Ausgabe einer Ausführung.</summary>
    /// <param name="from">Ab diesem Zeichen, wenn die Ausgabe in Teilen kommt.</param>
    public async Task<IActionResult> OnGetOutputAsync(Guid id, int? wait, int from, CancellationToken ct)
    {
        if (await commands.WaitAsync(id, wait ?? 0, ct) is not { } run) return NotFound();
        return new JsonResult(Show(run, await db.Agents.Where(a => a.Id == run.AgentId).Select(a => a.Hostname).FirstOrDefaultAsync(ct) ?? "", Math.Max(0, from)));
    }

    public async Task<IActionResult> OnGetRunsAsync(Guid? agent, Guid? command, int? take, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var rows = await (await commands.RunsAsync(ct)).Where(r => (agent == null || r.AgentId == agent) && (command == null || r.CommandId == command)).OrderByDescending(r => r.StartedUtc).Take(Math.Clamp(take ?? 50, 1, 500))
            .Join(db.Agents, r => r.AgentId, a => a.Id, (r, a) => new { Run = new AiCommandRunEntity { Id = r.Id, AgentId = r.AgentId, CommandId = r.CommandId, Name = r.Name, Shell = r.Shell, Changes = r.Changes, Actor = r.Actor, Seconds = r.Seconds, StartedUtc = r.StartedUtc, FinishedUtc = r.FinishedUtc, ExitCode = r.ExitCode, Problem = r.Problem, Milliseconds = r.Milliseconds }, a.Hostname })
            .ToListAsync(ct);
        return new JsonResult(rows.OrderByDescending(r => r.Run.StartedUtc).Select(r => new
        {
            r.Run.Id, r.Run.Name, device = r.Run.AgentId, r.Hostname, command = r.Run.CommandId, r.Run.Changes, by = r.Run.Actor, r.Run.StartedUtc, state = AiCommandService.StateOf(r.Run, now), r.Run.ExitCode, r.Run.Problem, seconds = Math.Round(r.Run.Milliseconds / 1000d, 1),
        }));
    }

    /// <summary>Mehr Ausgabe auf einmal bringt ein KI-Programm nicht unter.</summary>
    private const int Part = 40_000;

    private Shown Show(AiCommandRunEntity r, string hostname, int from)
    {
        var (state, whole) = (AiCommandService.StateOf(r, time.GetUtcNow()), !commands.ByKey);
        from = Math.Min(from, r.Output.Length);
        var output = whole ? r.Output : r.Output.Substring(from, Math.Min(Part, r.Output.Length - from));
        var hint = state switch
        {
            "running" => commands.ByKey ? "Läuft noch. Die Ausgabe holt get_command_run, sobald sie da ist." : null,
            "lost" => "Das Gerät hat sich dazu nicht mehr gemeldet.",
            _ => !whole && from + output.Length < r.Output.Length ? $"Die Ausgabe ist länger. Weiter geht es mit from = {from + output.Length}." : null,
        };
        return new(true, r.Id, r.Name, r.AgentId, hostname, r.CommandId, r.Shell, r.Changes, r.Actor, r.StartedUtc, state, hint, r.ExitCode, r.Problem, r.TimedOut, Math.Round(r.Milliseconds / 1000d, 1), output, r.Errors, r.Truncated, r.Output.Length, whole ? r.Script : null);
    }

    // ---- Für die Seite ----
    public string RowsJson => Texts.Json(Rows);
    public string TemplatesJson => Texts.Json(_templates.Select(t => new Template(t.Info.Key, t.Info.Name, t.Info.Hint, t.Input.Changes, AiCommandTemplate.Platforms(t.Input), t.Input.WindowsShell ?? ScriptShells.PowerShell,
        t.Input.Windows ?? "", t.Input.Linux ?? "", t.Input.Mac ?? "", t.Input.Seconds ?? ScriptResultDto.DefaultSeconds, t.Info.BuiltIn, t.Info.Changed, t.Info.Gone, Rows.Any(r => r.Name.Equals(t.Info.Name, StringComparison.OrdinalIgnoreCase)))));
}
