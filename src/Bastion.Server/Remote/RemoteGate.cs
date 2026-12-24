using Bastion.Server.Data;
using Bastion.Server.Pages.Shared;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Remote;

/// <summary>
/// Setzt die Regeln für die Fernwartung durch (ab 0.70.3). Gefragt wird beim Öffnen und bei jeder Aktion, gleich nach dem Recht. Die Oberfläche graut
/// Gesperrtes nur aus, entschieden wird hier. Laufende Sitzungen bleiben.
/// </summary>
public sealed class RemoteGate(BastionDbContext db, RemoteRules rules, UserAccess userAccess, AuditLog audit)
{
    private readonly Dictionary<Guid, RemoteSource> _known = [];

    public async Task<RemoteSource> SourceAsync(AgentEntity agent, CancellationToken ct)
        => _known.TryGetValue(agent.Id, out var known) ? known : _known[agent.Id] = await rules.ResolveAsync(db, agent, ct);

    public async Task<RemoteSource> SourceAsync(NetworkDeviceEntity device, CancellationToken ct)
        => _known.TryGetValue(device.Id, out var known) ? known : _known[device.Id] = (await rules.ResolveAsync(db, [device], ct))[device.Id];

    public Task<Dictionary<Guid, NetworkLocks>> NetworkLocksAsync(IReadOnlyCollection<NetworkDeviceEntity> devices, CancellationToken ct) => rules.NetworkLocksAsync(db, devices, ct);

    /// <summary>Warum die Funktion an diesem Gerät gesperrt ist, null = erlaubt.</summary>
    public async Task<string?> LockAsync(AgentEntity agent, string function, CancellationToken ct) => (await SourceAsync(agent, ct)).Lock(RemoteFunctions.GroupOf(agent), function);

    /// <summary>Wie <see cref="LockAsync"/>, als ganzer Satz und mit Eintrag im Activity Feed.</summary>
    public async Task<string?> DenyAsync(AgentEntity agent, CancellationToken ct, params string[] functions)
        => Refused(await SourceAsync(agent, ct), RemoteFunctions.GroupOf(agent), functions) is { } no ? await NoteAsync(no.Function, no.Text, agent, agent.Id) : null;

    public async Task<string?> DenyAsync(NetworkDeviceEntity device, CancellationToken ct, params string[] functions)
        => Refused(await SourceAsync(device, ct), RemoteFunctions.NetworkDevice, functions) is { } no ? await NoteAsync(no.Function, no.Text, device, device.Id) : null;

    private static (string Function, string Text)? Refused(RemoteSource source, char group, string[] functions)
        => functions.FirstOrDefault(f => source.Lock(group, f) is not null) is not { } function ? null
            : (function, $"„{RemoteFunctions.Find(function).Label}“ ist für dieses Gerät gesperrt ({source.Locks![RemoteFunctions.Of(group, function)]}).");

    private async Task<string> NoteAsync(string function, string text, AuditTarget target, Guid device)
    {
        if (rules.Remember(userAccess.UserId, device, function, DateTimeOffset.UtcNow)) await audit.WriteAsync("remote.blocked", target, RemoteFunctions.Find(function).Label, CancellationToken.None, text);
        return text;
    }

    /// <summary>Netzwerkgeräte des Kunden, die unter dieser Adresse stehen. So führt der Weg über den Agent nicht an ihrer Sperre vorbei.</summary>
    public async Task<string?> DenyTargetAsync(AgentEntity agent, string host, CancellationToken ct, params string[] functions)
    {
        if (agent.SiteId is null) return null;
        host = host.Trim('[', ']').TrimEnd('.');
        var customer = await db.Sites.Where(s => s.Id == agent.SiteId).Select(s => s.CustomerId).FirstOrDefaultAsync(ct);
        foreach (var device in await db.NetworkDevices.AsNoTracking().Where(d => d.CustomerId == customer && (d.Host.ToLower() == host.ToLower() || d.Ip == host)).ToListAsync(ct))
            if (await DenyAsync(device, ct, functions) is { } problem) return problem;
        return null;
    }

    /// <summary>Adressen der Netzwerkgeräte beim Kunden, deren Weboberfläche gesperrt ist.</summary>
    public async Task<IReadOnlySet<string>> LockedHostsAsync(AgentEntity agent, string function, CancellationToken ct)
    {
        var customer = await db.Sites.Where(s => s.Id == agent.SiteId).Select(s => (Guid?)s.CustomerId).FirstOrDefaultAsync(ct);
        var devices = await db.NetworkDevices.AsNoTracking().Where(d => d.CustomerId == customer).ToListAsync(ct);
        var sources = await rules.ResolveAsync(db, devices, ct);
        return devices.Where(d => sources[d.Id].Lock(RemoteFunctions.NetworkDevice, function) is not null).SelectMany(d => new[] { d.Host, d.Ip }).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Antwort auf einen gesperrten Aufruf: im eigenen Fenster eine Seite, sonst eine Meldung als JSON.</summary>
    public static IActionResult Refuse(PageModel page, string function, string hostname, Guid device, string problem)
        => page.Request.Headers["Sec-Fetch-Mode"] == "navigate" || page.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.Ordinal)
            ? OfflineView.Locked(page, RemoteFunctions.Find(function).Label, hostname, device, problem) : new JsonResult(new { ok = false, message = problem });

    /// <summary>Recht und Regel in einem: null = erlaubt, sonst die Antwort.</summary>
    public async Task<IActionResult?> RefuseAsync(PageModel page, AgentEntity agent, string permission, CancellationToken ct)
        => RemoteFunctions.For(permission) is { } function && await DenyAsync(agent, ct, function) is { } problem ? Refuse(page, function, agent.Hostname, agent.Id, problem) : null;
}
