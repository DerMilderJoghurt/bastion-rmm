using Bastion.Server.Auth;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Agents;

public static class AgentEndpoints
{
    public static IEndpointRouteBuilder MapAgentEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost(AgentProtocol.RegisterPath, RegisterAsync)
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.Registration);

        app.MapPost(AgentProtocol.UninstalledPath, Uninstalls.ReportEndpoint)
            .AllowAnonymous() // Prüfung selbst: einmaliger Beleg, die Zugangsdaten sind dann schon gelöscht
            .RequireRateLimiting(RateLimits.Install);

        app.MapPost(RemovedAgents.ReinstallPath, RemovedAgents.ReinstallEndpoint)
            .AllowAnonymous() // Prüfung selbst: Id und Geheimnis eines gelöschten Geräts
            .RequireRateLimiting(RateLimits.Install);

        app.MapGet(AgentProtocol.ProofPath, ServerAddresses.ProofEndpoint)
            .AllowAnonymous() // Der Agent schickt hier absichtlich kein Geheimnis: Er weiß noch nicht, wer antwortet
            .RequireRateLimiting(RateLimits.Install);
        app.MapGet(ServerAddresses.EchoPath, ServerAddresses.EchoEndpoint).AllowAnonymous().RequireRateLimiting(RateLimits.Install);

        app.MapGet(AgentProtocol.CertificatePath, Tls.ServerCertificates.ProofEndpoint)
            .AllowAnonymous() // Agents und Bastion Connect fragen hier, bevor sie dem Zertifikat vertrauen, und schicken nur eine Zufallszahl
            .RequireRateLimiting(RateLimits.Install);
        app.MapGet(Tls.AcmeOrder.ChallengePath + "/{token}", Tls.AcmeOrder.Endpoint).AllowAnonymous();

        app.MapHub<AgentHub>(AgentProtocol.HubPath);
        app.MapHub<AgentTrialHub>(AgentProtocol.TrialHubPath);

        app.MapGet(AgentDownloadLinks.DownloadPathPrefix + "{rid}", Download)
            .AllowAnonymous() // Prüfung selbst: angemeldeter Admin oder gültiger Download-Link
            .RequireRateLimiting(RateLimits.Download);
        // Auto-Update: nur für angemeldete Agents, die Datei ist zusätzlich signiert.
        app.MapGet("/api/agent/update/{rid}", UpdateDownload)
            .RequireAuthorization(new Microsoft.AspNetCore.Authorization.AuthorizeAttribute { AuthenticationSchemes = AgentAuthenticationHandler.SchemeName });
        app.MapGet("/api/agent/extensions/{id}", (string id, HttpContext http, Bastion.Server.Updates.ExtensionCatalog extensions) =>
            {
                if (extensions.FileFor(id) is not { } file) return Results.NotFound();
                http.Response.Headers.CacheControl = "no-store";
                return Results.File(file, "application/octet-stream");
            })
            .RequireAuthorization(new Microsoft.AspNetCore.Authorization.AuthorizeAttribute { AuthenticationSchemes = AgentAuthenticationHandler.SchemeName });
        app.MapGet("/api/agent/sensors/{id}/{version}", (string id, string version, HttpContext http, Bastion.Server.Sensors.SensorCatalog sensors) =>
            {
                if (!Guid.TryParse(http.User.FindFirst(AgentAuthenticationHandler.AgentIdClaim)?.Value, out var agent) || sensors.ZipOf(id, version, agent) is not { } zip) return Results.NotFound();
                http.Response.Headers.CacheControl = "no-store";
                return Results.Bytes(zip, "application/zip");
            })
            .RequireAuthorization(new Microsoft.AspNetCore.Authorization.AuthorizeAttribute { AuthenticationSchemes = AgentAuthenticationHandler.SchemeName });
        app.MapGet("/api/agent/sensors/{id}/{version}/{platform}", async (string id, string version, string platform, HttpContext http, Bastion.Server.Sensors.SensorCatalog sensors, Bastion.Server.Sensors.SensorPrograms programs) =>
            {
                if (!Guid.TryParse(http.User.FindFirst(AgentAuthenticationHandler.AgentIdClaim)?.Value, out var agent) || sensors.ProgramOf(id, version, platform, agent) is not { } program) return Results.NotFound();
                http.Response.Headers.CacheControl = "no-store";
                try { return Results.File(await programs.FileAsync(platform, program, http.RequestAborted), "application/octet-stream"); }
                catch (Bastion.Sensors.SensorException ex) { return Results.Text(ex.Message, "text/plain", System.Text.Encoding.UTF8, StatusCodes.Status503ServiceUnavailable); }
            })
            .RequireAuthorization(new Microsoft.AspNetCore.Authorization.AuthorizeAttribute { AuthenticationSchemes = AgentAuthenticationHandler.SchemeName });
        app.MapGet("/api/agent/tools/{name}/{rid}", ToolDownload)
            .RequireAuthorization(new Microsoft.AspNetCore.Authorization.AuthorizeAttribute { AuthenticationSchemes = AgentAuthenticationHandler.SchemeName });
        app.MapGet("/api/agent/packages/{job:guid}/{sha}", Bastion.Server.OwnPackages.OwnDownloads.Endpoint)
            .RequireAuthorization(new Microsoft.AspNetCore.Authorization.AuthorizeAttribute { AuthenticationSchemes = AgentAuthenticationHandler.SchemeName });
        // Das Skript am Gerät hat keine eigene Anmeldung, sein Link ist verschlüsselt, gilt für eine Datei und verfällt.
        app.MapGet(Bastion.Server.Blocks.BlockFiles.Path + "{token}", Bastion.Server.Blocks.BlockFiles.DownloadAsync).AllowAnonymous();
        SshFiles.Map(app);
        SpeedTests.Map(app);
        return app;
    }

    private static IResult ToolDownload(string name, string rid, string? version, HttpContext http, Bastion.Server.Updates.AgentToolCatalog tools, Bastion.Server.Updates.ToolReleases releases,
        Bastion.Server.Updates.ScreenPackages screens, ILogger<AgentHub> logger)
    {
        // Der Bildschirmteil gehört zum Agent-Paket.
        if (name == Bastion.Server.Updates.ScreenPackages.Tool)
        {
            if (screens.FileFor(version, rid) is not { } screen) return Results.NotFound();
            logger.LogInformation("Agent {AgentId} lädt den Bildschirmteil {File}", http.User.FindFirst(AgentAuthenticationHandler.AgentIdClaim)?.Value, Path.GetFileName(screen));
            http.Response.Headers.CacheControl = "no-store";
            return Results.File(screen, "application/zip", Path.GetFileName(screen), enableRangeProcessing: true);
        }
        // Name und Plattform nur aus den festen Listen, nie direkt aus der Anfrage. Die Version muss es hier geben.
        var tool = Bastion.Server.Updates.AgentToolCatalog.Names.FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        var platform = Bastion.Server.Updates.AgentToolCatalog.Rids.FirstOrDefault(r => string.Equals(r, rid, StringComparison.OrdinalIgnoreCase));
        if (tool is null || platform is null) return Results.NotFound();
        var id = http.User.FindFirst(AgentAuthenticationHandler.AgentIdClaim)?.Value;
        var path = tool == Bastion.Server.Updates.AgentToolCatalog.Connect ? tools.Find(tool, platform)?.Path : Guid.TryParse(id, out var agent) ? releases.FileFor(agent, platform, tool, version) : null;
        if (path is null) return Results.NotFound();
        logger.LogInformation("Agent {AgentId} lädt Zusatzprogramm {File}", id, Path.GetFileName(path));
        http.Response.Headers.CacheControl = "no-store";
        return Results.File(path, "application/zip", $"{tool}-{platform}.zip", enableRangeProcessing: true);
    }

    private static IResult UpdateDownload(string rid, HttpContext http, Bastion.Server.Updates.AgentReleases releases, ILogger<AgentHub> logger)
    {
        // Welche Version es ist, bestimmt wie beim Angebot die Freigabe für dieses Gerät.
        var platform = AgentPackageCatalog.FindPlatform(rid);
        var id = Guid.Parse(http.User.FindFirst(AgentAuthenticationHandler.AgentIdClaim)!.Value);
        var package = platform is not null && releases.ForDownload(id, platform.Rid) is { } release ? releases.Package(release, platform) : null;
        if (platform is null || package is null) return Results.NotFound();

        logger.LogInformation("Agent {AgentId} lädt Update {File}",
            http.User.FindFirst(AgentAuthenticationHandler.AgentIdClaim)?.Value, platform.FileName);
        http.Response.Headers.CacheControl = "no-store";
        return Results.File(package.Path, platform.ContentType, platform.FileName,
            lastModified: package.BuiltUtc, enableRangeProcessing: true);
    }

    private static async Task<IResult> Download(
        string rid,
        string? t,
        HttpContext http,
        Bastion.Server.Updates.AgentReleases releases,
        AgentDownloadLinks links,
        ILogger<AgentHub> logger)
    {
        var platform = AgentPackageCatalog.FindPlatform(rid);
        if (platform is null) return Results.NotFound();

        // Angemeldeter Benutzer mit dem Recht „Agent-Pakete laden“ (für irgendeinen Kunden) oder gültiger Link.
        var isAdmin = http.User.Identity?.IsAuthenticated == true
                      && (await http.RequestServices.GetRequiredService<Bastion.Server.Users.UserAccess>().GetAsync(http.RequestAborted))
                          .HasAny(Bastion.Server.Users.Permissions.TokensViewDownload);
        if (!isAdmin && !links.IsValid(t, platform.Rid))
        {
            logger.LogWarning("Agent-Download {Rid} ohne gültigen Link von {Ip}", platform.Rid, http.Connection.RemoteIpAddress);
            return Results.NotFound(); // nicht verraten, ob es das Paket gibt
        }

        var package = releases.InstallPackage(platform);
        if (package is null) return Results.NotFound();

        logger.LogInformation("Agent-Paket {File} heruntergeladen von {Ip} ({Via})",
            platform.FileName, http.Connection.RemoteIpAddress, isAdmin ? "Weboberfläche" : "Installationslink");
        http.Response.Headers.CacheControl = "no-store";
        return Results.File(package.Path, platform.ContentType, platform.FileName,
            lastModified: package.BuiltUtc, enableRangeProcessing: true);
    }

    private static async Task<IResult> RegisterAsync(
        RegisterRequest request,
        BastionDbContext db,
        IOptions<BastionOptions> options,
        HttpContext http,
        InstallTokens installTokens,
        AgentConnectionTracker tracker,
        AuditLog audit,
        RemovedAgents removed,
        ILogger<AgentHub> logger,
        CancellationToken ct)
    {
        // Erst das Token eines Standorts prüfen (Gerät landet direkt dort), dann das globale aus der Konfiguration.
        var token = request.EnrollmentToken ?? "";
        Guid? siteId = null;
        InstallTokenEntity? own = null;
        if (token.StartsWith(SiteTokens.Prefix, StringComparison.Ordinal))
        {
            var hash = SiteTokens.Hash(token);
            siteId = await db.Sites.Where(s => s.EnrollmentTokenHash == hash).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);
        }
        else if (token.StartsWith(InstallTokens.Prefix, StringComparison.Ordinal))
        {
            // Befristetes Token aus dem Dialog „Agent installieren“.
            var install = await installTokens.FindValidAsync(token, ct);
            if (install is not null)
            {
                siteId = install.SiteId;
                install.Enrollments++;
                install.LastUsedUtc = DateTimeOffset.UtcNow;
                if (install.OwnerUserId is not null) own = install;
            }
        }
        var expected = options.Value.EnrollmentToken;
        var globalValid = !string.IsNullOrEmpty(expected) && SecretHasher.FixedTimeEquals(token, expected);
        if (siteId is null && !globalValid)
        {
            logger.LogWarning("Registrierung mit ungültigem Token von {Ip}", http.Connection.RemoteIpAddress);
            await audit.WriteAsAsync(null, AuditLog.AgentActor, "device.register", Truncate(request.Hostname, 255), ct: ct, error: "Installations-Token ungültig oder abgelaufen");
            return Results.Unauthorized();
        }

        if (siteId is not null && await Customers.PlaceDeletion.BlockedAsync(db, null, siteId, ct) is { } blocked)
        {
            logger.LogWarning("Registrierung von {Ip} an Standort {SiteId} abgelehnt, er wird gerade gelöscht", http.Connection.RemoteIpAddress, siteId);
            await audit.WriteAsAsync(null, AuditLog.AgentActor, "device.register", AuditTarget.Device(Guid.Empty, Truncate(request.Hostname, 255), siteId) with { AgentId = null }, ct: ct, error: blocked);
            return Results.Unauthorized();
        }

        if (request.ProtocolVersion != AgentProtocol.Version)
            return Results.Problem($"Protokollversion {request.ProtocolVersion} wird nicht unterstützt.", statusCode: 400);

        var secret = SecretHasher.NewSecret();
        if (await DeviceReturn.ReclaimAsync(db, tracker, request.Previous, siteId, SecretHasher.Hash(secret), ct) is { } returned)
        {
            if (own is not null) (own.EnrolledAgentId, own.EnrolledUtc) = (returned.Id, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync(ct); // Zähler des Installations-Tokens
            logger.LogInformation("Agent {AgentId} ({Hostname}) neu installiert, Eintrag weiterverwendet", returned.Id, returned.Hostname);
            await audit.WriteAsAsync(null, AuditLog.AgentActor, "device.return", returned, $"Agent {Truncate(request.AgentVersion, 64)}", ct);
            return Results.Ok(new RegisterResponse(returned.Id, secret));
        }

        var agent = new AgentEntity
        {
            Id = Guid.CreateVersion7(),
            SecretHash = SecretHasher.Hash(secret),
            SiteId = siteId,
            Hostname = Truncate(request.Hostname, 255),
            OsPlatform = Truncate(request.OsPlatform, 32),
            AgentVersion = Truncate(request.AgentVersion, 64),
            CreatedUtc = DateTimeOffset.UtcNow,
            LastRemoteIp = http.Connection.RemoteIpAddress?.ToString(),
        };
        db.Agents.Add(agent);
        if (own is not null) (own.EnrolledAgentId, own.EnrolledUtc) = (agent.Id, agent.CreatedUtc);
        await db.SaveChangesAsync(ct);
        // Der alte Eintrag war samt Kunde oder Standort gelöscht, das Gerät ist absichtlich wieder da.
        if (request.Previous is { } previous) await removed.ForgetAsync(previous.AgentId, previous.AgentSecret);

        logger.LogInformation("Neuer Agent {AgentId} ({Hostname}) registriert, Standort {SiteId}",
            agent.Id, agent.Hostname, siteId?.ToString() ?? "nicht zugeordnet");
        await audit.WriteAsAsync(null, AuditLog.AgentActor, "device.register", agent, $"Agent {agent.AgentVersion}", ct);
        return Results.Ok(new RegisterResponse(agent.Id, secret));
    }

    private static string Truncate(string? value, int max)
        => string.IsNullOrEmpty(value) ? "" : value.Length <= max ? value : value[..max];
}
