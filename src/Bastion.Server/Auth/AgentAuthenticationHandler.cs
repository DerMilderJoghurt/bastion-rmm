using System.Security.Claims;
using System.Text.Encodings.Web;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Auth;

/// <summary>
/// Prüft Agent-ID und Agent-Geheimnis aus den HTTP-Headern beim Aufbau der Hub-Verbindung.
/// </summary>
public sealed class AgentAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    BastionDbContext db)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Agent";
    public const string AgentIdClaim = "bastion:agent_id";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(AgentProtocol.AgentIdHeader, out var idValue) ||
            !Request.Headers.TryGetValue(AgentProtocol.AgentSecretHeader, out var secretValue))
            return AuthenticateResult.NoResult();

        if (!Guid.TryParse(idValue, out var agentId) || string.IsNullOrEmpty(secretValue))
            return AuthenticateResult.Fail("Ungültige Agent-Zugangsdaten");

        // Auch aus dem Archiv: Meldet sich der Agent wieder, kommt das Gerät zurück.
        var hash = await DeviceArchive.All(db).AsNoTracking()
            .Where(a => a.Id == agentId)
            .Select(a => a.SecretHash)
            .FirstOrDefaultAsync(Context.RequestAborted);

        // Nur für die Verbindung selbst: Der Agent eines gelöschten Kunden oder Standorts soll sich deinstallieren.
        var removed = hash is null && Request.Path.StartsWithSegments(AgentProtocol.HubPath);
        if (removed)
            hash = await db.RemovedAgents.AsNoTracking().Where(a => a.Id == agentId).Select(a => a.SecretHash).FirstOrDefaultAsync(Context.RequestAborted);

        if (hash is null || !SecretHasher.Verify(secretValue.ToString(), hash))
            return AuthenticateResult.Fail("Ungültige Agent-Zugangsdaten");

        var identity = new ClaimsIdentity([new Claim(AgentIdClaim, agentId.ToString())], SchemeName);
        if (removed) identity.AddClaim(new(RemovedAgents.Claim, "1"));
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}
