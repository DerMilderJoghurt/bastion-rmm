using System.Text.Json;
using Bastion.Server.ActiveDirectory;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Microsoft365;

/// <summary>Was im Active Directory des Kunden geschehen soll, bevor es in Microsoft 365 weitergeht. Schon geprüft: Der Benutzer darf das.</summary>
/// <param name="Server">Der Domänencontroller mit Agent.</param>
/// <param name="Id">Kennung des Kontos im Active Directory.</param>
/// <param name="Admin">Darf auch Konten mit Macht über die Domäne ändern.</param>
/// <param name="Text">Fürs Protokoll.</param>
public sealed record M365AdStep(Guid Server, string Id, string Op, AdChangeDto Change, bool Admin, string Text) { public string? Password { get; init; } }

/// <summary>
/// Verbindet ein Konto in Microsoft 365 mit seinem Konto im Active Directory desselben Kunden (ab 0.116.0). Das geht, wenn Entra es von dort hat und auf einem Domänencontroller der Agent läuft.
/// So erledigt ein Auftrag beides, und beim Benutzer steht alles zusammen.
/// </summary>
public sealed class M365Directory(BastionDbContext db, AdDesk desk, AgentConnectionTracker tracker, AgentActionService actions, AdRefresher refresher, AuditLog audit)
{
    /// <param name="At">Stelle des Kontos im Baum.</param>
    public sealed record Account(AgentEntity Server, bool Online, AdWorld World, AdTree Tree, int At)
    {
        public AdObjectDto Item => Tree[At];
    }

    /// <summary>Die Domänencontroller eines Kunden mit ihrer Domäne, der erreichbare zuerst.</summary>
    public async Task<List<(AgentEntity Server, AdBaseDto Base)>> ServersAsync(Guid customer, CancellationToken ct)
    {
        var rows = await db.AgentSnapshots.AsNoTracking().Where(s => s.Kind == AdKinds.Base).Join(db.Agents.AsNoTracking().Include(a => a.Site).Where(a => a.Site!.CustomerId == customer && a.RemovalRequestedUtc == null), s => s.AgentId, a => a.Id, (s, a) => new { Server = a, s.DataJson, s.AtUtc }).ToListAsync(ct);
        return [.. rows.OrderByDescending(r => tracker.IsConnected(r.Server.Id)).ThenByDescending(r => r.AtUtc).Select(r => (r.Server, Base: AdDesk.Read<AdBaseDto>(r.DataJson))).Where(r => r.Base is not null).Select(r => (r.Server, r.Base!))];
    }

    /// <returns>null = kommt nicht aus dem Active Directory, oder auf dem Domänencontroller läuft kein Agent.</returns>
    public async Task<Account?> FindAsync(Guid customer, M365User user, CancellationToken ct)
    {
        if (!user.Synced || user.AdName is not { Length: > 0 } sam) return null;
        foreach (var (server, b) in await ServersAsync(customer, ct))
        {
            if (user.AdDomain is { Length: > 0 } domain && !domain.Equals(b.Domain, StringComparison.OrdinalIgnoreCase) && !domain.Equals(b.Netbios, StringComparison.OrdinalIgnoreCase)) continue;
            var world = await desk.LoadAsync(server.Id, ct, AdKinds.Base, AdKinds.Objects);
            if (world.Tree is { } tree && tree.FindSam(sam) is >= 0 and var at && tree[at].Kind == AdObjectKinds.User) return new(server, tracker.IsConnected(server.Id), world, tree, at);
        }
        return null;
    }

    /// <summary>Der umgekehrte Weg: das Konto in Microsoft 365 zu einem im Active Directory.</summary>
    public static async Task<(M365TenantEntity Tenant, M365User User)?> CloudAsync(BastionDbContext db, Guid customer, AdBaseDto? domain, string? sam, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(sam)) return null;
        foreach (var t in await db.M365Tenants.AsNoTracking().Where(t => t.CustomerId == customer).OrderBy(t => t.Name).ToListAsync(ct))
        {
            var users = M365Areas.Read<M365Users>(await db.M365Areas.AsNoTracking().Where(a => a.TenantId == t.Id && a.Kind == M365Areas.Users).Select(a => a.DataJson).FirstOrDefaultAsync(ct)).Users;
            if (users.Find(u => u.Synced && sam.Equals(u.AdName, StringComparison.OrdinalIgnoreCase) && (u.AdDomain is not { Length: > 0 } d || domain is null || d.Equals(domain.Domain, StringComparison.OrdinalIgnoreCase) || d.Equals(domain.Netbios, StringComparison.OrdinalIgnoreCase))) is { } found) return (t, found);
        }
        return null;
    }

    /// <summary>Prüft die Rechte und bereitet den Auftrag vor.</summary>
    /// <exception cref="MicrosoftSetupException">Der Benutzer darf das nicht, oder der Domänencontroller ist nicht erreichbar.</exception>
    public M365AdStep Prepare(Account a, EffectiveAccess access, string op, AdChangeDto change, string? password = null)
    {
        var customer = a.Server.Site?.CustomerId;
        if (!access.Has(Permissions.DevicesView, customer)) throw new MicrosoftSetupException("Den Domänencontroller dieses Kunden darfst du in Bastion nicht sehen.");
        foreach (var right in AdChanges.Rights(op, change, a.Tree, [a.Item.Id]))
            if (!access.Has(right, customer)) throw new MicrosoftSetupException($"Dafür fehlt dir das Recht „{Permissions.LabelOf(right)}“.");
        var admin = access.Has(Permissions.AdAdminAccounts, customer);
        if (!admin && AdChanges.Guarded(a.Tree, op, [a.Item.Id], change) is { } refusal) throw new MicrosoftSetupException(refusal);
        if (!a.Online) throw new MicrosoftSetupException($"Der Domänencontroller {a.Server.Hostname} ist gerade offline. Im Active Directory geht deshalb nichts.");
        return new(a.Server.Id, a.Item.Id, op, change, admin, AdChanges.Describe(a.Tree, op, [a.Item.Id], change, a.World.Base)) { Password = password };
    }

    /// <returns>Was dabei auffiel, etwa die Gruppen, aus denen das Konto ging.</returns>
    /// <exception cref="MicrosoftSetupException">Es hat nicht geklappt.</exception>
    public async Task<string?> RunAsync(M365AdStep step, M365Changes.Actor by, CancellationToken ct)
    {
        Dictionary<string, string> args = new() { ["op"] = step.Op, ["ids"] = step.Id, ["data"] = JsonSerializer.Serialize(step.Change, JsonSerializerOptions.Web), ["admin"] = step.Admin ? "1" : "0" };
        if (step.Password is { Length: > 0 } password) args["password"] = password;
        var result = await actions.RunAsync(step.Server, AgentActions.AdAction, args, by.Name, ct);
        var done = (AdDesk.Read<List<AdChangedDto>>(result.Output) ?? []).FirstOrDefault();
        var error = result.Failure() ?? done?.Error;
        var text = done?.Note is { Length: > 0 } note ? $"{step.Text}. {note}" : step.Text;
        await audit.WriteAsAsync(by.Id, by.Name, "ad." + step.Op, await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == step.Server, ct) is { } server ? server : (AuditTarget?)null, text.Length > 1800 ? text[..1800] + " …" : text, CancellationToken.None, error);
        if (error is not null) throw new MicrosoftSetupException(error);
        _ = refresher.Ask(step.Server, by.Name, AdRefresher.Touched(step.Op));
        return done?.Note;
    }
}
