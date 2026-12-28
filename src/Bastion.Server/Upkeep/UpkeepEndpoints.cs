using Bastion.Server.Auth;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Upkeep;

/// <summary>Schnittstelle für den Reiter „Wartung“ und für das Einspielen in der Ersteinrichtung (ab 0.75.0).</summary>
public static class UpkeepEndpoints
{
    public const string CodeHeader = "X-Setup-Code";
    public sealed record CreateRequest(string? Password, string? Password2);
    public sealed record NamesRequest(string[]? Names);
    public sealed record CheckRequest(string? Name, Guid? Upload, string? Password);
    public sealed record UpdateStart(string? Version, string? Password, string? Password2, bool ReplaceBuilt);
    public sealed record RestoreRequest(Guid Check, bool Safety);

    private const string Occupied = "Bastion ist gerade mit etwas anderem beschäftigt. Versuch es gleich noch einmal.";

    private static BackupService.Actor Actor(HttpContext http) => new(UserAccess.GetUserId(http.User), http.User.Identity?.Name ?? "", http.Connection.RemoteIpAddress?.ToString() ?? "");
    private static IResult Fail(string message) => Results.Json(new { ok = false, message });
    private static IResult Started(UpkeepJob? job) => job is null ? Fail(Occupied) : Results.Json(new { ok = true, job });

    private static string? Problem(string? password, string? again) => password != again ? "Die Kennwörter stimmen nicht überein." : (password ?? "").Length < PasswordPolicy.MinLength ? $"Das Kennwort braucht mindestens {PasswordPolicy.MinLength} Zeichen." : null;

    private static async ValueTask<object?> GuardAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        http.Response.Headers.CacheControl = "no-store";
        if (!HttpMethods.IsGet(http.Request.Method))
        {
            try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
        }
        return await next(context);
    }

    private sealed record UpkeepRight(string Key);
    private static void Needs(this IEndpointConventionBuilder route, string right) => route.WithMetadata(new UpkeepRight(right));

    public static void MapUpkeep(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/maintenance").RequireAuthorization().AddEndpointFilter(GuardAsync).AddEndpointFilter(async (context, next) =>
        {
            var users = context.HttpContext.RequestServices.GetRequiredService<UserAccess>();
            if (users.ActorId is null) return Results.Unauthorized();
            // Jede Adresse nennt ihr Recht selbst. Fehlt es dort, geht nichts.
            var right = context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<UpkeepRight>()?.Key;
            return right is not null && (await users.GetAsync(context.HttpContext.RequestAborted)).HasGlobal(right) ? await next(context) : Results.Forbid();
        });
        api.MapGet("/", (BackupService backups) => Results.Json(new { job = backups.Job, backups = backups.List().Select(b => new { b.Name, b.Size, b.CreatedUtc, b.Version, Reason = BackupReasons.Label(b.Reason), b.Problem }) })).Needs(Permissions.SystemMaintainView);
        api.MapPost("/backups", (CreateRequest request, BackupService backups, HttpContext http) => Problem(request.Password, request.Password2) is { } problem ? Fail(problem) : Started(backups.Create(request.Password!, BackupReasons.Manual, Actor(http)))).Needs(Permissions.SystemMaintainBackup);
        api.MapGet("/backups/{name}", async (string name, BackupService backups, AuditLog audit) =>
        {
            if (backups.PathOf(name) is not { } path) return Results.NotFound();
            await audit.WriteAsync("system.backup.download", name);
            return Results.File(path, "application/octet-stream", name, enableRangeProcessing: true);
        }).Needs(Permissions.SystemMaintainRestore);
        api.MapGet("/emergency-sheet", async (EmergencySheet sheet, HttpContext http, AuditLog audit) =>
        {
            var file = sheet.Create(await sheet.FactsAsync(http.Request, http.RequestAborted));
            await audit.WriteAsync("system.emergency-sheet");
            return Results.File(file, "application/pdf", EmergencySheet.FileName);
        }).Needs(Permissions.SystemMaintainSheet);
        api.MapPost("/backups/delete", async (NamesRequest request, BackupService backups, AuditLog audit) =>
        {
            var gone = (request.Names ?? []).Take(500).Where(backups.Delete).ToList();
            foreach (var name in gone) await audit.WriteAsync("system.backup.delete", name);
            return gone.Count == 0 ? Fail("Die Sicherung lässt sich gerade nicht löschen.") : Results.Json(new { ok = true, count = gone.Count });
        }).Needs(Permissions.SystemMaintainDelete);
        api.MapPost("/restart", async (BackupService backups, AuditLog audit) =>
        {
            if (backups.Busy) return Fail(Occupied);
            await audit.WriteAsync("system.restart");
            return backups.Restart() ? Results.Json(new { ok = true }) : Fail(Occupied);
        }).Needs(Permissions.SystemMaintainRestart);
        api.MapPost("/check-updates", async (UpdateChecks checks, AuditLog audit) =>
        {
            // Ohne das Abbruchsignal der Anfrage: Das Ergebnis steht auch nach dem Schließen der Seite da.
            if (await checks.CheckAsync(CancellationToken.None) is not { } report) return Fail("Die Suche läuft gerade schon.");
            await audit.WriteAsync("system.check", "", report.Rows.Where(r => r.State == "update").Select(r => $"{r.Name} {r.Latest}").ToList() is { Count: > 0 } found ? $"Gefunden: {string.Join(", ", found)}" : "Alles aktuell");
            return Results.Json(new { ok = true });
        }).Needs(Permissions.SystemMaintainCheck);
        api.MapPost("/update", async (UpdateStart request, BackupService backups, UpdateService updates, HttpContext http) =>
        {
            if (Problem(request.Password, request.Password2) is { } problem) return Fail(problem);
            if (!UpdateService.IsNewer(request.Version)) return Fail("Diese Version ist nicht neuer als die laufende.");
            var docker = await updates.ViewAsync(http.RequestAborted);
            if (!docker.Ready) return Fail(docker.Problem ?? "Der Docker-Socket ist nicht eingebunden.");
            if (docker.Built && !request.ReplaceBuilt) return Fail("Bestätige, dass dein selbst gebautes Image ersetzt wird.");
            return Started(backups.Update(request.Version!, request.Password!, Actor(http)));
        }).Needs(Permissions.SystemMaintainUpdate);
        MapRestore(api);

        // Ersteinrichtung: Noch gibt es keine Benutzer, der Code aus dem Log ersetzt die Anmeldung.
        var setup = app.MapGroup("/api/setup").AllowAnonymous().AddEndpointFilter(GuardAsync).AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var code = http.RequestServices.GetRequiredService<SetupState>().Code;
            if (code is null || !SecretHasher.FixedTimeEquals(http.Request.Headers[CodeHeader].ToString().Trim().ToUpperInvariant(), code)) return Results.Unauthorized();
            return await http.RequestServices.GetRequiredService<BastionDbContext>().Users.AnyAsync(http.RequestAborted) ? Results.Unauthorized() : await next(context);
        });
        setup.MapGet("/", (BackupService backups) => Results.Json(new { job = backups.Job })).RequireRateLimiting(RateLimits.Install);
        MapRestore(setup.MapGroup("").RequireRateLimiting(RateLimits.Login));

        // Nach dem Neustart gilt die alte Anmeldung nicht mehr. Die Kennung kennt nur, wer das Einspielen gestartet hat.
        app.MapGet("/api/restore/{id}", (string id, BackupService backups) => backups.ResultOf(id) is { } r ? Results.Json(new { r.Ok, r.Message }) : Results.NotFound()).AllowAnonymous().RequireRateLimiting(RateLimits.Install);
    }

    private static void MapRestore(RouteGroupBuilder api)
    {
        // Rohdaten statt Formular: Eine Sicherung kann viele GB groß sein und soll nicht erst zwischengespeichert werden.
        api.MapPost("/upload", async (HttpContext http, BackupService backups) =>
        {
            if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = null;
            try
            {
                var (id, header) = await backups.UploadAsync(http.Request.Body, http.Request.ContentLength, http.RequestAborted);
                return Results.Json(new { ok = true, upload = id, header.Version, header.CreatedUtc });
            }
            catch (BackupException ex) { return Fail(ex.Message); }
            catch (IOException ex) when (!http.RequestAborted.IsCancellationRequested) { return Fail(ex.Message); }
        }).Needs(Permissions.SystemMaintainRestore);
        api.MapPost("/check", (CheckRequest request, BackupService backups) => string.IsNullOrEmpty(request.Password) ? Fail("Gib das Kennwort der Sicherung ein.") : Started(backups.Check(request.Name, request.Upload, request.Password))).Needs(Permissions.SystemMaintainRestore);
        api.MapPost("/restore", (RestoreRequest request, BackupService backups, HttpContext http) => backups.Restore(request.Check, request.Safety, Actor(http)) is { } job ? Started(job) : Fail("Die Prüfung ist abgelaufen. Prüf die Sicherung bitte noch einmal.")).Needs(Permissions.SystemMaintainRestore);
    }
}
