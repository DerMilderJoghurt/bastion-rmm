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
        return app;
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
