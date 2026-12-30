using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Credentials;

/// <param name="Host">Ziel hinter dem Gerät, null = das Gerät selbst.</param>
/// <param name="Shown">Adresse für Anzeige und Protokoll.</param>
/// <param name="Scope">Auftrag an den Agent, wenn weitere Netze im Spiel sind, sonst null.</param>
public sealed record ReadyCredential(AgentEntity Agent, CredentialEntity Credential, AccessSecrets Secrets, string? Host, string Shown, string? Scope)
{
    public string Details => $"Zugang „{CredentialRules.Title(Credential)}“, {Shown}, Port {Credential.Port}";
}

/// <summary>Prüft vor dem Verbinden alles, was für einen gespeicherten Zugang gilt: Rechte, Sperren, Geltung, Stand des Geräts und die Bestätigung.</summary>
public sealed class CredentialOpener(BastionDbContext db, CredentialBook book, CredentialSecrets secrets, RemoteGate gate, AgentConnectionTracker tracker, UserAccess userAccess, UserService users, TimeProvider time)
{
    /// <param name="given">Code oder Kennwort zur Bestätigung.</param>
    /// <returns>Ask = „code“ oder „password“, wenn der Benutzer sich erst noch bestätigen muss.</returns>
    public async Task<(ReadyCredential? Ready, string? Problem, string? Ask)> OpenAsync(AgentEntity agent, Guid credential, string kind, string? given, HttpContext http, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var customer = agent.Site?.CustomerId;
        if (userAccess.UserId is not { } uid || await db.Users.FirstOrDefaultAsync(u => u.Id == uid, ct) is not { } me) return (null, "Bitte neu anmelden.", null);
        var (c, problem) = await book.UsableAsync(credential, agent, access, uid, kind, ct);
        if (c is null) return (null, problem, null);
        var own = CredentialRules.Addresses(agent.NetworkJson);
        var host = CredentialRules.Behind(c, own);
        if (!access.Has(host is null ? ConnectModes.Permission(kind) : Permissions.VpnNetworkTunnel, customer)) return (null, "Dafür fehlt dir das Recht.", null);
        var functions = RemoteFunctions.ForConnect(kind, c.Port, host is not null);
        if ((await gate.DenyAsync(agent, ct, functions) ?? (host is null ? null : await gate.DenyTargetAsync(agent, host, ct, functions))) is { } locked) return (null, locked, null);
        if (!tracker.IsConnected(agent.Id)) return (null, "Das Gerät ist offline.", null);
        var needed = host is null ? AgentFeatures.ConnectMinVersion : AgentFeatures.NetScanMinVersion;
        if (!AgentFeatures.Supports(agent.AgentVersion, needed)) return (null, $"Dafür braucht das Gerät mindestens Agent {needed}, installiert ist {agent.AgentVersion}.", null);
        if (secrets.Read(c) is not { } secret) return (null, "Das gespeicherte Kennwort lässt sich nicht mehr entschlüsseln. Trag es im Zugang neu ein.", null);
        string? scope = null;
        if (host is not null && ExtraNets.Supported(agent) && await ExtraNets.FindAsync(db, ExtraNets.Device, agent.Id, ct) is { } place
            && ExtraNets.Containing(host, await ExtraNets.ForAsync(db, place, ct)) is { } net) scope = $"{ConnectModes.Scope(kind, c.Port, host)}:{net}";
        if (c.Confirm)
        {
            var way = CredentialConfirm.WayOf(me);
            if (given is null) return (null, null, way);
            if (await CredentialConfirm.CheckAsync(users, db, me, given, http, time.GetUtcNow(), ct) is { } wrong) return (null, wrong, way);
        }
        return (new(agent, c, secret, host, c.Host ?? (own.Count > 0 ? own[0] : agent.Hostname), scope), null, null);
    }
}
