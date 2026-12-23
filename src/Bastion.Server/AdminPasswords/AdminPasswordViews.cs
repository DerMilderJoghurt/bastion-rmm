using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.AdminPasswords;

/// <summary>Ein Kennwort für die Oberfläche, ohne das Kennwort selbst. Zeiten in Millisekunden.</summary>
public sealed record PasswordEntry(Guid Id, string Account, long Created, long? From, long? To, string Reason);

/// <summary>Stand des verwalteten Kontos am Gerät und im Dialog.</summary>
/// <param name="NextHint">Wovon der nächste Wechsel abhängt: viewed, regular oder requested.</param>
public sealed record AccountView(Guid Id, string Name, bool Online, bool Windows, long? LastSeen, string Account, bool Own, string State, string Label, string Tone, string? Message, string Rule,
    long? Next, string? NextHint, int Hours, long? Viewed, string? ViewedBy, bool CanView, bool CanRotate, PasswordEntry? Current, PasswordEntry? Pending, IReadOnlyList<PasswordEntry> Old);

/// <summary>Was die Oberfläche zu den Admin-Kennwörtern zeigt. Kennwörter selbst kommen hier nie vor.</summary>
public static class AdminPasswordViews
{
    /// <summary>Zustand in Worten und als Farbe.</summary>
    public static (string Label, string Tone) Describe(string state, bool open, bool requested) => state switch
    {
        AccountStates.Off => ("Nicht mehr verwaltet", "outline"),
        AccountStates.DomainController => ("Domänencontroller", "outline"),
        AccountStates.Laps => ("Windows LAPS", "outline"),
        AccountStates.Failed => ("Fehlgeschlagen", "bad"),
        AccountStates.OldAgent => ("Agent zu alt", "warn"),
        _ when open => ("Wechsel offen", "warn"),
        _ when requested => ("Wechsel vorgemerkt", "info"),
        AccountStates.Waiting => ("Wartet auf Abmeldung", "info"),
        AccountStates.New => ("Noch kein Kennwort", "info"),
        _ => ("Aktuell", "ok"),
    };

    public static bool Excluded(string state) => state is AccountStates.DomainController or AccountStates.Laps;

    /// <returns>null, wenn es an dem Gerät nichts zu verwalten gibt und nie gab.</returns>
    public static async Task<AccountView?> ForAsync(BastionDbContext db, PasswordRules rules, AgentEntity agent, bool online, bool canView, bool canRotate, CancellationToken ct)
    {
        var account = await db.AdminAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.AgentId == agent.Id, ct);
        var (rule, from) = await rules.ForAsync(db, agent.Id, ct);
        if (account is null && !rule.Enabled) return null;
        account ??= new AdminAccountEntity { AgentId = agent.Id, State = AccountStates.New };
        var all = await db.AdminPasswords.AsNoTracking().Where(p => p.AgentId == agent.Id && p.RemovedUtc == null).OrderByDescending(p => p.CreatedUtc).Take(200).ToListAsync(ct);
        AdminPasswordEntity? current = all.FirstOrDefault(p => p.State == PasswordStates.Current), pending = all.FirstOrDefault(p => p.State == PasswordStates.Pending);
        var (label, tone) = Describe(account.State, pending is not null, account.RequestedBy is not null);
        var (next, hint) = account.State == AccountStates.Off || Excluded(account.State) || current is null ? (null, null) : account.RequestedBy is not null ? (null, "requested")
            : (AdminPasswordService.AfterView(account, rule, current), AdminPasswordService.Regular(rule, current)) switch
            {
                ({ } viewed, { } regular) when regular < viewed => (regular, "regular"), ({ } viewed, _) => (viewed, "viewed"), (_, { } regular) => (regular, "regular"), _ => ((DateTimeOffset?)null, (string?)null),
            };
        var name = account.Account.Length > 0 ? account.Account : rule.AccountFor(agent.OsPlatform);
        return new(agent.Id, agent.Hostname, online, agent.OsPlatform == "windows", Ms(agent.LastSeenUtc), name, name == Shared.Contracts.AdminAccountStates.OwnAccount, account.State, label, tone, account.Message,
            char.ToUpperInvariant(from[0]) + from[1..], Ms(next), hint, rule.Hours, Ms(account.ViewedUtc), account.ViewedBy, canView, canRotate && account.State != AccountStates.Off && !Excluded(account.State),
            Entry(current), Entry(pending), all.Where(p => p.State == PasswordStates.Old).Select(p => Entry(p)!).ToList());
    }

    private static PasswordEntry? Entry(AdminPasswordEntity? p) => p is null ? null : new(p.Id, p.Account, p.CreatedUtc.ToUnixTimeMilliseconds(), Ms(p.FromUtc), Ms(p.ToUtc), p.EndReason ?? "");
    private static long? Ms(DateTimeOffset? t) => t?.ToUnixTimeMilliseconds();

    /// <summary>Kennwort herausgeben. Vorher muss der Aufrufer das Recht geprüft haben, protokolliert wird hier.</summary>
    public static async Task<string?> RevealAsync(BastionDbContext db, PasswordVault vault, Users.AuditLog audit, AgentEntity agent, Guid password, bool copy, string user, CancellationToken ct)
    {
        var row = await db.AdminPasswords.AsNoTracking().FirstOrDefaultAsync(p => p.Id == password && p.AgentId == agent.Id && p.RemovedUtc == null, ct);
        if (row is null || vault.Reveal(agent.Id, row.Secret) is not { } plain) return null;
        var which = row.State switch { PasswordStates.Current => "gilt jetzt", PasswordStates.Pending => "offener Wechsel", _ => $"früheres Kennwort bis {row.ToUtc?.ToLocalTime():dd.MM.yyyy HH:mm}" };
        // Erst protokollieren, dann herausgeben.
        await audit.WriteAsync(copy ? "adminpassword.copy" : "adminpassword.view", agent, $"{row.Account}, {which}", ct);
        // Ab dem ersten Ansehen läuft die Frist bis zum Wechsel, weiteres Ansehen verlängert sie nicht.
        if (row.State != PasswordStates.Old)
        {
            var since = row.CreatedUtc;
            await db.AdminAccounts.Where(a => a.AgentId == agent.Id && (a.ViewedUtc == null || a.ViewedUtc < since))
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.ViewedUtc, DateTimeOffset.UtcNow).SetProperty(a => a.ViewedBy, user), ct);
        }
        return plain;
    }
}
