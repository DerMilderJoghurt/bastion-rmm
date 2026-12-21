using Bastion.Server.Auth;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Agents;

public static class AgentEndpoints
{
    public static IEndpointRouteBuilder MapAgentEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost(AgentProtocol.RegisterPath, RegisterAsync)
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.Registration);

        app.MapHub<AgentHub>(AgentProtocol.HubPath);

        app.MapGet(AgentDownloadLinks.DownloadPathPrefix + "{rid}", Download)
            .AllowAnonymous() // Prüfung selbst: angemeldeter Admin oder gültiger Download-Link
            .RequireRateLimiting(RateLimits.Download);
        return app;
    }

    private static IResult Download(
        string rid,
        string? t,
        HttpContext http,
        AgentPackageCatalog catalog,
        AgentDownloadLinks links,
        ILogger<AgentHub> logger)
    {
        var platform = AgentPackageCatalog.FindPlatform(rid);
        if (platform is null) return Results.NotFound();

        var isAdmin = http.User.Identity?.IsAuthenticated == true;
        if (!isAdmin && !links.IsValid(t, platform.Rid))
        {
            logger.LogWarning("Agent-Download {Rid} ohne gültigen Link von {Ip}", platform.Rid, http.Connection.RemoteIpAddress);
            return Results.NotFound(); // nicht verraten, ob es das Paket gibt
        }

        var package = catalog.Find(platform);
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
        ILogger<AgentHub> logger,
        CancellationToken ct)
    {
        var expected = options.Value.EnrollmentToken;
        if (string.IsNullOrEmpty(expected) || !SecretHasher.FixedTimeEquals(request.EnrollmentToken ?? "", expected))
        {
            logger.LogWarning("Registrierung mit ungültigem Token von {Ip}", http.Connection.RemoteIpAddress);
            return Results.Unauthorized();
        }

        if (request.ProtocolVersion != AgentProtocol.Version)
            return Results.Problem($"Protokollversion {request.ProtocolVersion} wird nicht unterstützt.", statusCode: 400);

        var secret = SecretHasher.NewSecret();
        var agent = new AgentEntity
        {
            Id = Guid.CreateVersion7(),
            SecretHash = SecretHasher.Hash(secret),
            Hostname = Truncate(request.Hostname, 255),
            OsPlatform = Truncate(request.OsPlatform, 32),
            AgentVersion = Truncate(request.AgentVersion, 64),
            CreatedUtc = DateTimeOffset.UtcNow,
            LastRemoteIp = http.Connection.RemoteIpAddress?.ToString(),
        };
        db.Agents.Add(agent);
        await db.SaveChangesAsync(ct);

        logger.LogInformation("Neuer Agent {AgentId} ({Hostname}) registriert", agent.Id, agent.Hostname);
        return Results.Ok(new RegisterResponse(agent.Id, secret));
    }

    private static string Truncate(string? value, int max)
        => string.IsNullOrEmpty(value) ? "" : value.Length <= max ? value : value[..max];
}
