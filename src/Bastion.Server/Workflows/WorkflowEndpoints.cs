using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Workflows;

/// <summary>Die Webadresse eines Workflows für andere Programme und die Glocke oben auf jeder Seite.</summary>
public static class WorkflowEndpoints
{
    private const int MaxBody = 64 * 1024, MaxValues = 50, Shown = 50;

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/hooks/workflows/{id:guid}/{secret}", HookAsync).AllowAnonymous().DisableAntiforgery().RequireRateLimiting(RateLimits.Hook);
        var api = app.MapGroup("/api/workflow-notices").RequireAuthorization();
        api.MapGet("", NoticesAsync);
        api.MapPost("/read", ReadAsync);
    }

    /// <summary>
    /// Ein anderes Programm startet einen Workflow. Der Schlüssel steht in der Adresse und lässt sich jederzeit erneuern.
    /// Die Antwort verrät nicht, ob es den Workflow gibt oder nur der Schlüssel falsch ist.
    /// </summary>
    private static async Task<IResult> HookAsync(Guid id, string secret, HttpRequest request, BastionDbContext db, WorkflowEngine engine, WorkflowSettings settings, ILogger<WorkflowEngine> logger, CancellationToken ct)
    {
        IResult Say(int status, string text) => Results.Json(new { ok = status < 300, message = text }, statusCode: status);
        if (await db.Workflows.AsNoTracking().FirstOrDefaultAsync(w => w.Id == id, ct) is not { } w || !WorkflowStore.Opens(w, secret))
        {
            logger.LogWarning("Aufruf einer Workflow-Adresse mit falschem Schlüssel von {Address}", request.HttpContext.Connection.RemoteIpAddress);
            return Say(404, "Diese Adresse gibt es nicht.");
        }
        var d = WorkflowDefinition.Parse(w.DefinitionJson);
        if (d.Triggers.Find(t => t.Kind == WorkflowCatalog.Hook) is not { } trigger) return Say(404, "Diese Adresse gibt es nicht.");
        if (!w.Enabled || settings.Stopped is not null) return Say(409, "Dieser Workflow ist ausgeschaltet.");
        if (request.ContentLength > MaxBody) return Say(413, "Der Inhalt ist zu groß.");

        Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
        using MemoryStream body = new();
        var buffer = new byte[8192];
        for (int n; (n = await request.Body.ReadAsync(buffer, ct)) > 0;) { if (body.Length + n > MaxBody) return Say(413, "Der Inhalt ist zu groß."); body.Write(buffer, 0, n); }
        if (body.Length > 0)
            try
            {
                using var json = JsonDocument.Parse(body.ToArray());
                if (json.RootElement.ValueKind != JsonValueKind.Object) return Say(400, "Der Inhalt muss ein JSON-Objekt sein.");
                foreach (var p in json.RootElement.EnumerateObject().Take(MaxValues))
                    values[p.Name] = WorkflowText.Clip((p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText()).Replace("\0", ""), 4000);
            }
            catch (JsonException) { return Say(400, "Der Inhalt ist kein gültiges JSON."); }

        Guid? device = null;
        if (trigger.With.GetValueOrDefault("device") != "false")
        {
            var name = values.GetValueOrDefault("device")?.Trim() ?? "";
            if (name.Length == 0) return Say(400, "In „device“ fehlt der Name oder die Id des Geräts.");
            var found = Guid.TryParse(name, out var known) ? await db.Agents.Where(a => a.Id == known).Select(a => a.Id).ToListAsync(ct)
                : await db.Agents.Where(a => a.Hostname.ToLower() == name.ToLower() && a.RemovalRequestedUtc == null).Select(a => a.Id).Take(2).ToListAsync(ct);
            if (found.Count != 1) return Say(found.Count == 0 ? 404 : 409, found.Count == 0 ? "Dieses Gerät gibt es nicht." : "Diesen Namen gibt es mehrmals. Schick stattdessen die Id des Geräts.");
            device = found[0];
        }
        values.Remove("device");
        await engine.AddAsync(db, w, [new(device, WorkflowCatalog.Hook, "Aufruf der Webadresse")], "", true, ct, values.Where(v => v.Key.Length <= 40).ToDictionary(v => v.Key, v => v.Value));
        await db.SaveChangesAsync(ct);
        engine.Signal();
        return Say(202, "Gestartet.");
    }

    private static async Task<IResult> NoticesAsync(UserAccess users, BastionDbContext db, HttpResponse response, CancellationToken ct)
    {
        response.Headers.CacheControl = "no-store";
        if (users.UserId is not { } me) return Results.Json(new { approvals = 0, unread = 0, items = Array.Empty<object>() });
        var list = await db.WorkflowNotices.AsNoTracking().Where(n => n.UserId == me).OrderByDescending(n => n.AtUtc).Take(Shown).ToListAsync(ct);
        var access = await users.GetAsync(ct);
        // Zahl am Menüpunkt: Läufe, die auf eine Freigabe warten, nur für den, der sie geben darf.
        var approvals = access.HasAny(Permissions.WorkflowsApprove) ? await Pages.Workflows.IndexModel.Seen(db, access).CountAsync(r => r.State == WorkflowRunEntity.Approval, ct) : 0;
        return Results.Json(new { approvals, unread = await db.WorkflowNotices.CountAsync(n => n.UserId == me && n.ReadUtc == null, ct), items = list.Select(n => new { n.Id, title = Texts.Say(n.Title), text = Texts.Say(n.Text), n.Link, at = n.AtUtc.ToUnixTimeMilliseconds(), read = n.ReadUtc != null }) });
    }

    /// <param name="id">Leer = alle gelesen.</param>
    private static async Task<IResult> ReadAsync(Guid? id, HttpContext http, UserAccess users, BastionDbContext db, TimeProvider time, CancellationToken ct)
    {
        if (!RelayEndpoints.IsSameOrigin(http)) return Results.StatusCode(403);
        if (users.UserId is not { } me) return Results.Ok();
        var now = time.GetUtcNow();
        await db.WorkflowNotices.Where(n => n.UserId == me && n.ReadUtc == null && (id == null || n.Id == id)).ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadUtc, now), ct);
        return Results.Ok();
    }
}
