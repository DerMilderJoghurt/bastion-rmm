using System.Text.Json;
using Bastion.Server.Demo;
using Bastion.Server.Upkeep;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Settings;

/// <summary>Protokolle von Bastion und PostgreSQL, live und zum Zurückblättern (ab 0.76.1).</summary>
[RequirePermission(Permissions.SystemMaintainView, global: true)]
[HandlerPermission(Permissions.SystemMaintainLogs, "File")]
public sealed class MaintenanceLogModel(ServerLogs logs, PostgresLog postgres, DemoMode demo, AuditLog audit) : PageModel
{
    /// <summary>So viele Zeilen kommen auf einmal, beim Mitlaufen und beim Zurückblättern.</summary>
    private const int Count = 500;

    public string Source { get; private set; } = ServerLogs.ServerKey;
    public ServerLogs Logs => logs;

    public static string NameOf(string source) => source == ServerLogs.DatabaseKey ? "PostgreSQL" : "Bastion";

    public async Task OnGetAsync(string? src, CancellationToken ct)
    {
        if (logs.Find(src) is not null) Source = src!;
        await audit.WriteAsync("system.log", null, NameOf(Source), ct);
    }

    /// <param name="before">Ältere Zeilen vor dieser Stelle.</param>
    /// <param name="after">Neuere Zeilen ab dieser Stelle.</param>
    /// <param name="day">Ab dem Beginn dieses Tages.</param>
    public async Task<IActionResult> OnGetLinesAsync(string? src, string? level, string? q, string? before, string? after, DateOnly? day, CancellationToken ct)
    {
        if (logs.Find(src) is not { } log || before is not null && !LogFiles.IsPosition(before) || after is not null && !LogFiles.IsPosition(after)) return BadRequest();
        var database = src == ServerLogs.DatabaseKey && !demo.Enabled;
        if (database && before is null) await postgres.CollectAsync(ct);
        var query = new LogQuery(AgentLogLevels.All.Any(l => l.Value == level) ? level! : AgentLogLevels.Info, q?.Trim() is { Length: > 0 } text ? text[..Math.Min(text.Length, 200)] : "");
        var from = after ?? (day is { } d ? LogFiles.StartOf(d) : null);
        var page = from is not null ? log.Newer(from, query, Count) : log.Older(before, query, Count);
        Response.Headers.CacheControl = "no-store";
        // Die Zeilen sind Daten und bleiben, wie sie sind.
        return Content(JsonSerializer.Serialize(new
        {
            lines = page.Lines.Select(l => new object?[] { l.Text, l.Level switch { >= 3 => "bad", 2 => "warn", 0 => "muted", _ => "" }, l.Position }),
            before = page.Before, after = page.After, end = page.End, off = database && postgres.Off, problem = database ? postgres.Problem : null,
        }, JsonSerializerOptions.Web), "application/json");
    }

    public async Task<IActionResult> OnGetFileAsync(string? src, CancellationToken ct)
    {
        if (logs.Find(src) is not { } log) return BadRequest();
        await audit.WriteAsync("system.log", null, $"{NameOf(src!)}, heruntergeladen", ct);
        Response.ContentType = "text/plain; charset=utf-8";
        Response.Headers.ContentDisposition = $"attachment; filename=\"{src}-{DateTime.Now:yyyy-MM-dd_HH-mm}.log\"";
        Response.Headers.CacheControl = "no-store";
        await log.WriteAsync(Response.Body, ct);
        return new EmptyResult();
    }
}
