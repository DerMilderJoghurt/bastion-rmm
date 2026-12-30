using Bastion.Server.Agents;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Microsoft365;

/// <summary>
/// Welcher Benutzer aus Microsoft 365 an welchem Gerät arbeitet (ab 0.116.0). Entra und Intune kennen den Besitzer, der Agent meldet, wer gerade angemeldet ist oder zuletzt war.
/// </summary>
public static class M365Links
{
    /// <param name="Now">Gerade angemeldet.</param>
    /// <param name="Owner">Gehört ihm laut Entra oder Intune.</param>
    public sealed record Device(Guid Id, string Name, bool Online, bool Now, bool Owner);
    public sealed record Account(Guid Tenant, string TenantName, M365User User, bool Now, bool Owner);

    /// <summary>Gehört eine Anmeldung am Gerät zu diesem Konto? Ein lokales Konto mit demselben Namen zählt nicht.</summary>
    /// <param name="account">„DOMÄNE\anna“, „AzureAD\AnnaMuster“ oder „anna@example.com“.</param>
    internal static bool Same(string? account, string computer, M365User u)
    {
        if (string.IsNullOrWhiteSpace(account)) return false;
        if (account.Contains('@')) return account.Equals(u.Upn, StringComparison.OrdinalIgnoreCase);
        var at = account.IndexOf('\\');
        if (at < 0) return false;
        var (domain, name) = (account[..at], account[(at + 1)..]);
        if (name.Length == 0 || domain is "." or "" || domain.Equals(computer.Split('.')[0], StringComparison.OrdinalIgnoreCase)) return false;
        // Windows bildet den Namen bei Entra aus dem Anzeigenamen ohne Leerzeichen, höchstens 20 Zeichen.
        if (domain.Equals("AzureAD", StringComparison.OrdinalIgnoreCase)) return Plain(name) is { Length: > 0 } plain && (plain == Plain(u.Name) || plain.Length == 20 && Plain(u.Name).StartsWith(plain, StringComparison.Ordinal) || plain == Plain(u.Upn.Split('@')[0]));
        return u.Synced && name.Equals(u.AdName, StringComparison.OrdinalIgnoreCase);
    }
    private static string Plain(string text) => new([.. text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);

    /// <summary>Wer in der Tabelle eines Bereichs steht, ohne sie ganz zu laden.</summary>
    private static async Task<T> AreaAsync<T>(BastionDbContext db, Guid tenant, string area, CancellationToken ct) where T : new()
        => M365Areas.Read<T>(await db.M365Areas.AsNoTracking().Where(a => a.TenantId == tenant && a.Kind == area).Select(a => a.DataJson).FirstOrDefaultAsync(ct));

    private static bool Owns(M365Device d, M365User u) => d.Upn is { Length: > 0 } upn ? upn.Equals(u.Upn, StringComparison.OrdinalIgnoreCase) : d.User is { Length: > 0 } name && name.Equals(u.Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Wer sich gerade oder zuletzt angemeldet hat, in einheitlicher Schreibweise.</summary>
    private static (List<string> Now, string? Last) Logons(string? sessions, string? last, string computer, bool online)
        => (online ? [.. (DeviceSessions.Parse(sessions)?.Users ?? []).Select(u => DeviceSessions.Full(u.User, computer))] : [], last is { Length: > 0 } ? DeviceSessions.Full(last, computer) : null);

    /// <summary>Die Geräte eines Benutzers, die Bastion kennt.</summary>
    public static async Task<List<Device>> DevicesAsync(BastionDbContext db, M365TenantEntity t, M365User user, Func<Guid, bool> online, CancellationToken ct)
    {
        var match = await M365Match.LoadAsync(db, t.Id, ct);
        var owned = (await AreaAsync<M365Devices>(db, t.Id, M365Areas.Devices, ct)).Devices.Where(d => Owns(d, user)).Select(match.Find).OfType<M365Match.Agent>().Select(a => a.Id).ToHashSet();
        var agents = await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null && a.Site!.CustomerId == t.CustomerId).Select(a => new { a.Id, a.Hostname, Computer = a.SystemHostname ?? a.Hostname, a.SessionsJson, a.LastUser }).ToListAsync(ct);
        List<Device> found = [];
        foreach (var a in agents)
        {
            var on = online(a.Id);
            var (now, last) = Logons(a.SessionsJson, a.LastUser, a.Computer, on);
            var here = now.Any(x => Same(x, a.Computer, user));
            if (here || owned.Contains(a.Id) || Same(last, a.Computer, user)) found.Add(new(a.Id, a.Hostname, on, here, owned.Contains(a.Id)));
        }
        return [.. found.OrderByDescending(d => d.Now).ThenByDescending(d => d.Owner).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Die Konten in Microsoft 365, die zu einem Gerät gehören: sein Besitzer und wer angemeldet ist oder zuletzt war.</summary>
    public static async Task<List<Account>> AccountsAsync(BastionDbContext db, AgentEntity agent, bool online, CancellationToken ct)
    {
        if (agent.Site?.CustomerId is not { } customer) return [];
        List<Account> found = [];
        var (now, last) = Logons(agent.SessionsJson, agent.LastUser, agent.ComputerName, online);
        foreach (var t in await db.M365Tenants.AsNoTracking().Where(t => t.CustomerId == customer).OrderBy(t => t.Name).ToListAsync(ct))
        {
            var users = (await AreaAsync<M365Users>(db, t.Id, M365Areas.Users, ct)).Users;
            if (users.Count == 0) continue;
            var match = await M365Match.LoadAsync(db, t.Id, ct);
            var mine = (await AreaAsync<M365Devices>(db, t.Id, M365Areas.Devices, ct)).Devices.Where(d => (d.Upn ?? d.User) is { Length: > 0 } && match.Find(d)?.Id == agent.Id).ToList();
            foreach (var u in users)
            {
                var (here, owner) = (now.Any(x => Same(x, agent.ComputerName, u)), mine.Any(d => Owns(d, u)));
                if (here || owner || Same(last, agent.ComputerName, u)) found.Add(new(t.Id, t.Name, u, here, owner));
            }
        }
        return [.. found.OrderByDescending(a => a.Now).ThenByDescending(a => a.Owner)];
    }

    /// <summary>Das Gerät in Entra, zu dem dieser Agent gehört, je Microsoft 365 des Kunden, das seine BitLocker-Schlüssel herausgeben darf.</summary>
    public static async Task<List<(M365TenantEntity Tenant, Guid Device)>> VaultsAsync(BastionDbContext db, AgentEntity agent, CancellationToken ct)
    {
        List<(M365TenantEntity, Guid)> found = [];
        if (agent.Site?.CustomerId is not { } customer) return found;
        foreach (var t in await db.M365Tenants.AsNoTracking().Where(t => t.CustomerId == customer && t.Keys).ToListAsync(ct))
        {
            var match = await M365Match.LoadAsync(db, t.Id, ct);
            foreach (var d in (await AreaAsync<M365Devices>(db, t.Id, M365Areas.Devices, ct)).Devices) if (match.Find(d)?.Id == agent.Id && Guid.TryParse(d.Id, out var id)) found.Add((t, id));
        }
        return found;
    }
}
