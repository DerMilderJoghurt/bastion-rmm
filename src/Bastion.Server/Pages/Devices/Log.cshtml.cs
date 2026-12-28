using System.Globalization;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>
/// Zeigt das Log des Agents: frisch vom Gerät oder, wenn es aus ist, die Kopie auf dem Server (ab Agent 0.80.0). Ab Agent 0.74.0 in Teilen, sonst nur die letzten
/// Zeilen.
/// </summary>
public sealed class LogModel(BastionDbContext db, UserAccess userAccess, AgentActionService actions, AgentConnectionTracker tracker, AgentLogs logs, AuditLog audit) : PageModel
{
    public AgentEntity Device { get; private set; } = new();
    public AgentActionResult? Result { get; private set; }
    public bool Online { get; private set; }
    public const string FromServer = "server", FromDevice = "device";
    /// <summary>Woher das Log kommt: <see cref="FromServer"/> oder <see cref="FromDevice"/>.</summary>
    public string Source { get; private set; } = FromDevice;
    public bool Stored => Source == FromServer;
    /// <summary>Wann der Server zuletzt Zeilen bekam; null = er hat keine.</summary>
    public DateTimeOffset? StoredUtc { get; private set; }
    /// <summary>Warum der Server keine hat.</summary>
    public string Missing => !logs.On ? "In den Einstellungen unter „Daten & Aufbewahrung“ ist ausgeschaltet, dass die Agents ihre Logs an den Server schicken." : AgentFeatures.Supports(Device.AgentVersion, AgentFeatures.LogUploadMinVersion)
        ? "Dieser Agent hat noch kein Log an den Server geschickt. Das macht er kurz nach dem nächsten Verbinden." : $"Auf dem Server liegt das Log ab Agent {AgentFeatures.LogUploadMinVersion}. Der Agent aktualisiert sich nach dem nächsten Verbinden und schickt danach auch die älteren Zeilen.";
    public IReadOnlyList<string> Text { get; private set; } = [];
    /// <summary>Damit lädt die Seite ältere Zeilen nach; null: nichts mehr da.</summary>
    public string? Cursor { get; private set; }
    public int Lines { get; private set; }
    public string Level { get; private set; } = AgentLogLevels.Info;
    public string Search { get; private set; } = "";
    /// <summary>Zu diesem Tag gesprungen: Die Seite zeigt ihn und alles davor.</summary>
    public DateOnly? Day { get; private set; }
    /// <summary>Agents vor 0.72.0 halten das Log nur im Speicher.</summary>
    public bool Keeps => AgentFeatures.Supports(Device.AgentVersion, AgentFeatures.LogFileMinVersion);
    /// <summary>Ab 0.74.0: ältere Zeilen nachladen, das ganze Log durchsuchen und „Ausführliches Log“.</summary>
    public bool Pages => Stored || AgentFeatures.Supports(Device.AgentVersion, AgentFeatures.LogPagesMinVersion);
    /// <summary>So lange schreibt der Agent noch ausführlich mit.</summary>
    public DateTimeOffset? VerboseUntil { get; private set; }

    public static string? StyleOf(int rank) => rank switch { >= 3 => "bad", 2 => "warn", 0 => "muted", _ => null };

    /// <summary>Zeilen mit der Schwere ihrer Meldung. Fortsetzungszeilen gehören zur Meldung davor. Ältere Agents filtern nicht selbst.</summary>
    public IEnumerable<(string Text, string? Style)> Entries()
    {
        string? style = null;
        var wanted = true;
        foreach (var line in Text)
        {
            if (AgentLogLevels.LevelOf(line) is { } rank)
            {
                wanted = AgentLogLevels.Includes(Level, line);
                style = StyleOf(rank);
            }
            if (wanted) yield return (line, style);
        }
    }

    /// <summary>Gerätename und Zeitpunkt des Abrufs.</summary>
    public string FileName => $"agent-log-{new string(Device.Hostname.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').ToArray())}-{DateTime.Now:yyyy-MM-dd_HH-mm}.txt";

    private async Task<IActionResult?> LoadAsync(Guid id, int? lines, string? level, string? q, string? src, CancellationToken ct, string right = Permissions.AgentsLogView)
    {
        var agent = await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return NotFound();
        var access = await userAccess.GetAsync(ct);
        if (!access.Has(Permissions.DevicesView, agent.Site?.CustomerId)) return NotFound();
        if (!access.Has(right, agent.Site?.CustomerId)) return Forbid();
        Device = agent;
        Online = tracker.IsConnected(id);
        StoredUtc = await AgentLogs.LastAsync(db, id, ct);
        Source = src is FromServer or FromDevice ? src : Online ? FromDevice : FromServer;
        Lines = Math.Clamp(lines ?? 500, 10, 10_000);
        Level = AgentLogLevels.All.Any(l => l.Value == level) ? level! : AgentLogLevels.Info;
        Search = q?.Trim() is { Length: > 0 } text ? text[..Math.Min(text.Length, 200)] : "";
        return null;
    }

    private async Task FetchAsync(string? cursor, CancellationToken ct)
    {
        if (Stored)
        {
            var part = await AgentLogs.PageAsync(db, Device.Id, Lines, Level, Search, Day, cursor, AgentActions.MaxLogChars, ct);
            (Text, Cursor, Result) = (part.Lines, part.Cursor, new AgentActionResult(true, ""));
            return;
        }
        if (Day is { } d && cursor is null && d < DateOnly.MaxValue) cursor = AgentLogPage.Before(d.AddDays(1));
        var args = new Dictionary<string, string> { ["lines"] = Lines.ToString(CultureInfo.InvariantCulture), ["level"] = Level };
        if (Pages) (args["page"], args["q"], args["cursor"]) = ("1", Search, cursor ?? "");
        Result = await actions.RunAsync(Device.Id, AgentActions.Log, args, User.Identity?.Name ?? "", ct);
        if (!Result.Ok) return;
        if (Pages && JsonSerializer.Deserialize<AgentLogPage>(Result.Output ?? "", JsonSerializerOptions.Web) is { } page) (Text, Cursor) = (page.Lines, page.Cursor);
        else Text = string.IsNullOrEmpty(Result.Output) ? [] : Result.Output.Split('\n');
    }

    private Task<AgentActionResult> VerboseAsync(string on, CancellationToken ct)
        => actions.RunAsync(Device.Id, AgentActions.LogVerbose, new Dictionary<string, string> { ["on"] = on }.Where(a => a.Value.Length > 0).ToDictionary(), User.Identity?.Name ?? "", ct);

    private static DateTimeOffset? UntilOf(AgentActionResult r) => r.Ok && DateTimeOffset.TryParse(r.Output, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var until) ? until : null;

    public async Task<IActionResult> OnGetAsync(Guid id, int? lines, string? level, string? q, DateOnly? day, string? src, CancellationToken ct)
    {
        if (await LoadAsync(id, lines, level, q, src, ct) is { } refused) return refused;
        Day = Pages ? day : null;
        await FetchAsync(null, ct);
        if (Pages && !Stored && Result!.Ok) VerboseUntil = UntilOf(await VerboseAsync("", ct));
        await audit.WriteAsync("agent.log", Device, $"{Lines} Zeilen{(Stored ? " vom Server" : "")}", ct, Result!.Failure());
        return Page();
    }

    /// <summary>Zeilen vor der Stelle <paramref name="cursor"/>.</summary>
    public async Task<IActionResult> OnGetOlderAsync(Guid id, int? lines, string? level, string? q, string? cursor, string? src, CancellationToken ct)
    {
        if (await LoadAsync(id, lines, level, q, src, ct) is { } refused) return refused;
        if (!Pages || string.IsNullOrEmpty(cursor)) return BadRequest();
        await FetchAsync(cursor, ct);
        return new JsonResult(new { ok = Result!.Ok, message = Result.Message, cursor = Cursor, lines = Entries().Select(e => new[] { e.Text, e.Style ?? "" }) });
    }

    /// <summary>„Live“: die neuesten Zeilen vom Gerät, die Seite hängt an, was ihr fehlt.</summary>
    public async Task<IActionResult> OnGetNewAsync(Guid id, string? level, string? q, CancellationToken ct)
    {
        if (await LoadAsync(id, 200, level, q, FromDevice, ct) is { } refused) return refused;
        await FetchAsync(null, ct);
        return new JsonResult(new { ok = Result!.Ok, message = Result.Message, lines = Entries().Select(e => new[] { e.Text, e.Style ?? "" }) });
    }

    /// <summary>Alles, was der Server hat, ungefiltert als Textdatei.</summary>
    public async Task<IActionResult> OnGetFileAsync(Guid id, CancellationToken ct)
    {
        if (await LoadAsync(id, null, null, null, FromServer, ct, Permissions.AgentsLogDownload) is { } refused) return refused;
        if (StoredUtc is null) return NotFound();
        await audit.WriteAsync("agent.log", Device, "ganzes Log vom Server heruntergeladen", ct);
        Response.ContentType = "text/plain; charset=utf-8";
        Response.Headers.ContentDisposition = $"attachment; filename=\"{FileName}\"";
        Response.Headers.CacheControl = "no-store";
        await AgentLogs.WriteAsync(db, id, Response.Body, ct);
        return new EmptyResult();
    }

    public async Task<IActionResult> OnPostVerboseAsync(Guid id, bool on, CancellationToken ct)
    {
        if (await LoadAsync(id, null, null, null, FromDevice, ct, Permissions.AgentsLogVerbose) is { } refused) return refused;
        var result = await VerboseAsync(on ? "1" : "0", ct);
        await audit.WriteAsync("agent.logverbose", Device, on ? "eingeschaltet, 24 Stunden" : "ausgeschaltet", ct, result.Failure());
        return new JsonResult(new { ok = result.Ok, message = result.Message, until = UntilOf(result) });
    }
}
