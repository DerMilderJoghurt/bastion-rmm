using System.Text.Json;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;
using Raw = Bastion.Server.Pages.Jobs.IndexModel.Raw;

namespace Bastion.Server.Library;

/// <summary>Ein Lauf, wie ihn die Fenster in der Bibliothek, am Gerät und im Check zeigen. Kennwörter stehen schon in der Datenbank nur als ***.</summary>
internal static class ScriptRunView
{
    /// <param name="variables">Nur beim Test im Editor, siehe <see cref="ScriptFlights.Seen"/>.</param>
    /// <param name="source">Den Text eines selbst eingegebenen Skripts mitgeben.</param>
    /// <param name="part">Höchstens so viele Zeichen der Ausgabe ab <paramref name="from"/>, null = alle.</param>
    public static async Task<object> ShowAsync(BastionDbContext db, ScriptRunEntity r, string hostname, DateTimeOffset now, int from, int? part, CancellationToken ct, IReadOnlyList<Bastion.Shared.Contracts.ScriptVariableDto>? variables = null, bool source = false)
    {
        static Raw Say(string text) => new(text);
        var lost = ScriptLauncher.Lost(r, now);
        var version = r.ScriptId is { } id ? await db.ScriptVersions.AsNoTracking().Where(v => v.ScriptId == id && (r.Number == 0 ? v.Script!.CurrentId == v.Id : v.Number == r.Number)).Select(v => v.DefinitionJson).FirstOrDefaultAsync(ct) : null;
        var typed = await ScriptLauncher.OwnAsync(db, r, ct);
        var d = typed ?? Blocks.BlockCatalog.Find(r.Block)?.Script.Definition ?? (version is null ? null : ScriptDefinition.Parse(version));
        var (text, root) = ScriptResults.Split(r.Output);
        var data = ScriptResults.DataOf(root);
        from = Math.Clamp(from, 0, r.Output.Length);
        return new
        {
            ok = true, r.Id, r.Name, script = r.ScriptId, r.Number, device = r.AgentId, hostname, r.Occasion, by = r.Actor, started = r.StartedUtc.ToUnixTimeMilliseconds(), finished = r.FinishedUtc?.ToUnixTimeMilliseconds(), state = lost ? "lost" : r.State,
            summary = Say(r.Message), r.ExitCode, problem = lost ? ScriptLauncher.LostText : r.Problem, r.Trouble, r.Program, milliseconds = r.Milliseconds, r.TimedOut, r.Truncated,
            output = part is { } n ? r.Output.Substring(from, Math.Min(n, r.Output.Length - from)) : r.Output, length = r.Output.Length, errors = Say(r.Errors), text = Say(text),
            values = JsonSerializer.Deserialize<Dictionary<string, string>>(r.ValuesJson)!.Select(v => new { key = v.Key, label = Say(d?.Inputs.FirstOrDefault(i => i.Name == v.Key)?.Label ?? v.Key), value = v.Value }),
            results = d is null || r.FinishedUtc is null ? [] : ScriptResults.Values(d, data).Select(v => new { key = v.Output.Name, label = Say(v.Output.Label), value = Say(v.Value is null ? "" : ScriptTypes.Show(v.Output.Type, v.Value)), problem = v.Problem }),
            view = d?.View, result = data, own = typed?.Language,
            typed = source && typed is not null ? new { typed.Shell, typed.Edition, typed.Bits, typed.User, typed.Seconds, script = Say(typed.Script) } : null,
            variables = variables?.Select(v => new { name = Say(v.Name), v.Type, value = Say(v.Type == Bastion.Shared.Contracts.ScriptVariableDto.List ? string.Join(", ", v.Items ?? []) : v.Value) }),
            noVariables = variables is null && r.Occasion == ScriptRunEntity.ByTest && r.FinishedUtc is not null && r.Problem is null ? await MissingAsync(db, r, now, ct) : null,
        };
    }

    /// <summary>Warum nach einem Test keine Variablen da sind.</summary>
    private static async Task<string?> MissingAsync(BastionDbContext db, ScriptRunEntity r, DateTimeOffset now, CancellationToken ct)
    {
        var version = await db.Agents.AsNoTracking().Where(a => a.Id == r.AgentId).Select(a => a.AgentVersion).FirstOrDefaultAsync(ct);
        if (!Agents.AgentFeatures.Supports(version, Agents.AgentFeatures.ScriptVariablesMinVersion)) return $"Variablen und ihre Werte zeigt Bastion ab Agent {Agents.AgentFeatures.ScriptVariablesMinVersion}, installiert ist {version}.";
        return now - r.FinishedUtc > TimeSpan.FromMinutes(14) ? null : "Das Skript hat seine Variablen nicht gemeldet. In der Eingabeaufforderung passiert das nach „exit“ ohne /b, in Bash nach „exit“ mit einem eigenen „trap … EXIT“.";
    }

    /// <summary>Was die Einzelansicht eines Checks mit Skript zusätzlich zeigt: Rückgabewerte, Selbstheilungen und Vermerke zum Alarm.</summary>
    public static async Task<object> CheckAsync(BastionDbContext db, Guid check, Guid device, DateTimeOffset start, DateTimeOffset end, CancellationToken ct)
    {
        var runs = db.ScriptRuns.AsNoTracking().Where(r => r.CheckId == check && r.AgentId == device && r.StartedUtc >= start.AddHours(-2) && r.StartedUtc <= end);
        var codes = await runs.Where(r => r.Occasion == ScriptRunEntity.ByCheck && r.ResultUtc != null).OrderByDescending(r => r.StartedUtc).Take(5000).Select(r => new { r.ResultUtc, r.ExitCode }).ToListAsync(ct);
        var heals = await runs.Where(r => r.Occasion == ScriptRunEntity.ByHeal).OrderByDescending(r => r.StartedUtc).Take(200).Select(r => new { r.Id, r.Name, r.StartedUtc, r.FinishedUtc, r.State, r.Message, r.Problem }).ToListAsync(ct);
        var alarms = await db.CheckAlarms.AsNoTracking().Where(a => a.CheckId == check && a.DeviceId == device && a.StartedUtc <= end && (a.EndedUtc == null || a.EndedUtc >= start)).OrderByDescending(a => a.StartedUtc).Take(20)
            .Select(a => new { a.Status, a.StartedUtc, a.EndedUtc, a.HandledUtc, a.HandledBy, a.HandledNote, a.SnoozeUntilUtc }).ToListAsync(ct);
        return new
        {
            codes = codes.DistinctBy(c => c.ResultUtc).ToDictionary(c => c.ResultUtc!.Value.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture), c => c.ExitCode),
            heals = heals.Select(h => new { h.Id, name = new Raw(h.Name), started = h.StartedUtc.ToUnixTimeMilliseconds(), finished = h.FinishedUtc?.ToUnixTimeMilliseconds(), h.State, message = h.Problem ?? "", summary = new Raw(h.Message) }),
            alarms = alarms.Select(a => new { status = Checks.CheckViews.Status(a.Status), from = a.StartedUtc.ToUnixTimeMilliseconds(), to = a.EndedUtc?.ToUnixTimeMilliseconds(), handled = a.HandledUtc?.ToUnixTimeMilliseconds(), by = a.HandledBy, note = new Raw(a.HandledNote ?? ""), snooze = a.SnoozeUntilUtc?.ToUnixTimeMilliseconds() }),
        };
    }
}
