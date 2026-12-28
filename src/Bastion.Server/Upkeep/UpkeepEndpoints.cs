using Bastion.Server.Auth;
using Bastion.Server.Data;
using Bastion.Server.OwnPackages;
using Bastion.Server.OwnPackages.Storage;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Upkeep;

/// <summary>Schnittstelle für den Reiter „Wartung“ und für das Einspielen in der Ersteinrichtung (ab 0.75.0).</summary>
public static class UpkeepEndpoints
{
    public const string CodeHeader = "X-Setup-Code";
    /// <param name="Stored">Das hinterlegte Kennwort der automatischen Sicherung nehmen.</param>
    /// <param name="Stores">Nur an diesen Speicherorten ablegen, leer = an keinem, fehlt = an allen.</param>
    public sealed record CreateRequest(string? Password, string? Password2, bool Stored = false, Guid[]? Stores = null);
    /// <param name="Id">Ein eingerichteter Speicherort. Sonst gelten die Angaben nur für dieses Einspielen, Bastion speichert sie nicht.</param>
    /// <param name="Name">Nur beim Laden: die Sicherung.</param>
    /// <param name="Upload">Nur beim Laden: Kennung aus dem vorigen Versuch.</param>
    public sealed record StoreRequest(Guid? Id, string? Kind, string? Address, string? Server, int? Port, string? Share, string? Folder, string? User, string? Domain, string? Region, bool ByKey, bool Implicit, string? Fingerprint,
        string? Password, string? Key, string? Passphrase, string? Name, string? BackupPassword, Guid? Upload)
    {
        public StoreForm Form => new(Id, Kind, null, new(Address, Server, Port, Share, Folder, User, Domain, Region, ByKey, Implicit, false, Fingerprint), new(Password, Key, Passphrase));
        public override string ToString() => "StoreRequest";
    }
    public sealed record NamesRequest(string[]? Names);
    public sealed record CheckRequest(string? Name, Guid? Upload, string? Password);
    public sealed record UpdateStart(string? Version, string? Password, string? Password2, bool ReplaceBuilt);
    public sealed record RestoreRequest(Guid Check, bool Safety);

    private const string Occupied = "Bastion ist gerade mit etwas anderem beschäftigt. Versuch es gleich noch einmal.";

    private static BackupService.Actor Actor(HttpContext http) => new(UserAccess.GetUserId(http.User), http.User.Identity?.Name ?? "", http.Connection.RemoteIpAddress?.ToString() ?? "");
    private static ILogger Log(HttpContext http) => http.RequestServices.GetRequiredService<ILogger<BackupCopies>>();
    private static IResult Fail(string message) => Results.Json(new { ok = false, message });
    private static IResult Started(UpkeepJob? job) => job is null ? Fail(Occupied) : Results.Json(new { ok = true, job });

    private static string? Problem(string? password, string? again) => BackupStoreService.Problem(password, again);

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
        api.MapGet("/", async (BackupService backups, BackupStoreService stores, HttpContext http) =>
        {
            var rows = await BackupRow.ListAsync(backups, stores, http.RequestAborted);
            return Results.Json(new { job = backups.Job, backups = rows.Select(b => new { b.Name, b.Size, b.CreatedUtc, b.Version, Reason = BackupReasons.Label(b.Reason), b.Problem, onServer = b.Here, stores = b.Copies.Select(c => new { name = c.Store, state = c.Copy.State, error = c.Copy.Error, checkedUtc = c.Copy.AtUtc }) }) });
        }).Needs(Permissions.SystemMaintainView);
        api.MapPost("/backups", (CreateRequest request, BackupService backups, BackupPlans plans, HttpContext http) =>
        {
            if (!request.Stored && Problem(request.Password, request.Password2) is { } problem) return Fail(problem);
            var password = request.Stored ? plans.Open() : request.Password;
            return password is null ? Fail(plans.Plan.Password is null ? "Es ist noch kein Kennwort hinterlegt." : "Das hinterlegte Kennwort ist nicht mehr lesbar. Gib es neu ein.") : Started(backups.Create(password, BackupReasons.Manual, Actor(http), request.Stores));
        }).Needs(Permissions.SystemMaintainBackup);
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
        api.MapPost("/backups/delete", async (NamesRequest request, BackupService backups, BackupCopies copies, AuditLog audit) =>
        {
            var count = 0;
            List<StoreFailure> failed = [];
            foreach (var name in (request.Names ?? []).OfType<string>().Distinct().Take(500))
            {
                var here = backups.Delete(name);
                // Solange sie auf dem Server gerade gebraucht wird, bleibt sie auch an den Speicherorten.
                if (!here && backups.PathOf(name) is not null) continue;
                var (there, problems) = await copies.DeleteAsync(name, CancellationToken.None);
                failed.AddRange(problems);
                if (!here && there == 0) continue;
                count++;
                await audit.WriteAsync("system.backup.delete", name, problems.Count > 0 ? "Liegt noch auf " + string.Join(", ", problems.Select(p => p.Store)) : "");
            }
            return failed.Count > 0 ? Results.Json(new { ok = false, count, message = failed[0].Message, stores = failed.Select(p => p.Store).Distinct() })
                : count == 0 ? Fail("Die Sicherung lässt sich gerade nicht löschen.") : Results.Json(new { ok = true, count });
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
        // Direkt von einem Speicherort (ab 0.108.0). Zugangsdaten, die hier ankommen, speichert Bastion nicht und schreibt sie in kein Log.
        api.MapPost("/store/list", async (StoreRequest request, BackupStoreService stores, HttpContext http) =>
        {
            var (problem, kind, settings, secret) = await stores.SourceAsync(request.Form, http.RequestAborted);
            if (problem is not null) return Fail(problem);
            try
            {
                using var storage = PackageStorage.Create(kind, settings, secret, null);
                IReadOnlyList<StoredFile> files = [];
                await BackupCopies.GuardAsync(async (limit, _) => files = await storage.ListAsync(BackupFile.Extension, limit), http.RequestAborted);
                var found = files.Select(f => (File: f, Name: BackupNames.Read(f.Name))).Where(f => f.Name is not null).OrderByDescending(f => f.Name!.Value.At).ToList();
                Log(http).LogInformation("Sicherungen gesucht auf {Kind}, {Place}: {Count} gefunden", StoreKinds.Label(kind), AuditLog.OneLine(settings.Text(kind)), found.Count);
                return Results.Json(new { ok = true, count = found.Count, fingerprint = storage.SeenFingerprint ?? settings.Fingerprint,
                    backups = found.Take(500).Select(f => new { f.File.Name, f.File.Size, at = f.Name!.Value.At.ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), f.Name.Value.Version, reason = BackupReasons.Label(f.Name.Value.Reason) }) });
            }
            catch (StoreException ex)
            {
                Log(http).LogWarning("Sicherungen gesucht auf {Kind}, {Place}: {Message} ({Cause})", StoreKinds.Label(kind), AuditLog.OneLine(settings.Text(kind)), AuditLog.OneLine(ex.Message), AuditLog.OneLine(ex.InnerException?.Message ?? "keine weiteren Angaben"));
                return Results.Json(new { ok = false, message = ex.Message, help = ex.Help, fingerprint = ex.Fingerprint, trust = ex.Fingerprint is not null });
            }
        }).Needs(Permissions.SystemMaintainRestore);
        api.MapPost("/store/fetch", async (StoreRequest request, BackupStoreService stores, BackupService backups, HttpContext http) =>
        {
            if (string.IsNullOrEmpty(request.BackupPassword)) return Fail("Gib das Kennwort der Sicherung ein.");
            if (BackupNames.Read(request.Name) is null) return Fail("Wähl eine Sicherung aus.");
            var (problem, kind, settings, secret) = await stores.SourceAsync(request.Form, http.RequestAborted);
            if (problem is not null) return Fail(problem);
            var upload = request.Upload ?? Guid.NewGuid();
            return backups.Fetch(upload, () => PackageStorage.Create(kind, settings, secret, null), request.Name!, request.BackupPassword, Actor(http)) is { } job ? Results.Json(new { ok = true, job, upload }) : Fail(Occupied);
        }).Needs(Permissions.SystemMaintainRestore);
        api.MapPost("/restore", (RestoreRequest request, BackupService backups, HttpContext http) => backups.Restore(request.Check, request.Safety, Actor(http)) is { } job ? Started(job) : Fail("Die Prüfung ist abgelaufen. Prüf die Sicherung bitte noch einmal.")).Needs(Permissions.SystemMaintainRestore);
    }
}
