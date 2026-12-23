using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.AdminPasswords;

/// <summary>Zustand eines verwalteten Kontos. Ein offener Wechsel ist kein Zustand, sondern ein Kennwort mit dem Stand „pending“.</summary>
public static class AccountStates
{
    public const string New = "new", Ok = "ok", Waiting = "waiting", Failed = "failed", DomainController = "dc", Laps = "laps", OldAgent = "agent", Off = "off";
}

public static class PasswordStates { public const string Pending = "pending", Current = "current", Old = "old"; }

/// <summary>
/// Wechselt die Admin-Kennwörter (ab 0.70.0). Ein neues Kennwort steht zuerst als „pending“ in der Datenbank und geht dann ans Gerät. Bleibt die
/// Bestätigung aus, schickt Bastion später genau dasselbe noch einmal, nie ein weiteres neues. So gibt es höchstens zwei, von denen eines gilt.
/// </summary>
public sealed class AdminPasswordService(IServiceScopeFactory scopes, PasswordRules rules, PasswordVault vault, AgentActionService actions, AgentConnectionTracker tracker,
    TimeProvider time, ILogger<AdminPasswordService> logger) : BackgroundService
{
    private const int Parallel = 8;
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(24), RetryFailed = TimeSpan.FromHours(6), RetryOpen = TimeSpan.FromMinutes(5), RetryWaiting = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<Guid, byte> _busy = new();
    private readonly SemaphoreSlim _wake = new(0, 1);

    /// <summary>Eine Regel hat sich geändert, die Geräte sollen nicht bis zur nächsten Runde warten.</summary>
    public void Wake() { try { _wake.Release(); } catch (SemaphoreFullException) { } }

    public const string FirstReason = "Erstes Kennwort", RestoredReason = "Gerät aus einer Sicherung", KeyReason = "Schlüssel fehlte", AccountReason = "Anderes Konto";

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await _wake.WaitAsync(TimeSpan.FromMinutes(1), ct);
            try { await TickAsync(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Admin-Kennwörter nicht geprüft"); }
        }
    }

    internal async Task TickAsync(CancellationToken ct)
    {
        List<Guid> due = [];
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var accounts = await db.AdminAccounts.ToDictionaryAsync(a => a.AgentId, ct);
            if (!rules.Any && accounts.Values.All(a => a.State == AccountStates.Off)) return;
            var effective = await rules.ResolveAsync(db, db.Agents.Where(a => a.RemovalRequestedUtc == null), ct);
            var passwords = (await db.AdminPasswords.AsNoTracking().Where(p => p.RemovedUtc == null && p.State != PasswordStates.Old).ToListAsync(ct)).ToLookup(p => p.AgentId);
            var platforms = await db.Agents.Select(a => new { a.Id, a.OsPlatform }).ToDictionaryAsync(a => a.Id, a => a.OsPlatform, ct);
            foreach (var (id, rule) in effective)
            {
                var account = accounts.GetValueOrDefault(id);
                if (!rule.Rule.Enabled)
                {
                    // Das Konto bleibt am Gerät und sein letztes Kennwort hier, es wechselt nur nicht mehr.
                    if (account is { State: not AccountStates.Off }) { account.State = AccountStates.Off; account.Message = null; account.RequestedBy = null; }
                    continue;
                }
                if (account is null) db.AdminAccounts.Add(account = new AdminAccountEntity { AgentId = id, State = AccountStates.New });
                if (tracker.IsConnected(id) && platforms.GetValueOrDefault(id) is { } platform && Wants(account, rule.Rule, [.. passwords[id]], platform, time.GetUtcNow())) due.Add(id);
            }
            await db.SaveChangesAsync(ct);
        }
        await System.Threading.Tasks.Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = ct }, async (id, token) =>
        {
            try { await RunAsync(id, null, token); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Admin-Kennwort von {AgentId} nicht gewechselt", id); }
        });
    }

    /// <summary>Lohnt es sich, das Gerät jetzt zu fragen?</summary>
    internal bool Wants(AdminAccountEntity account, PasswordRule rule, IReadOnlyList<AdminPasswordEntity> passwords, string platform, DateTimeOffset now)
    {
        var pause = account.State switch
        {
            _ when passwords.Any(p => p.State == PasswordStates.Pending) && account.State != AccountStates.Failed => RetryOpen,
            AccountStates.Failed => RetryFailed, AccountStates.Waiting or AccountStates.OldAgent => RetryWaiting, AccountStates.New => RetryOpen, AccountStates.DomainController or AccountStates.Laps => CheckEvery, _ => TimeSpan.Zero,
        };
        if (account.RequestedBy is null && account.AttemptUtc is { } last && now - last < pause) return false;
        return Reason(account, rule, passwords, platform, now) is not null || account.CheckedUtc is null || now - account.CheckedUtc >= CheckEvery;
    }

    /// <summary>Warum das Kennwort jetzt zu wechseln ist; null = noch nicht.</summary>
    internal string? Reason(AdminAccountEntity account, PasswordRule rule, IReadOnlyList<AdminPasswordEntity> passwords, string platform, DateTimeOffset now)
    {
        if (passwords.FirstOrDefault(p => p.State == PasswordStates.Pending) is { } pending) return pending.Reason;
        if (account.RequestedBy is { } user) return ByHand(user);
        if (passwords.FirstOrDefault(p => p.State == PasswordStates.Current) is not { } current) return FirstReason;
        if (!current.Account.Equals(rule.AccountFor(platform), StringComparison.OrdinalIgnoreCase)) return AccountReason;
        if (vault.Ready && vault.Reveal(current.AgentId, current.Secret) is null) return KeyReason;
        if (AfterView(account, rule, current) is { } viewed && viewed <= now) return $"Angesehen von {account.ViewedBy}";
        return Regular(rule, current) is { } regular && regular <= now ? rule.Days == 1 ? "1 Tag vorbei" : $"{rule.Days} Tage vorbei" : null;
    }

    public static string ByHand(string user) => $"Von Hand durch {user}";

    internal static DateTimeOffset? AfterView(AdminAccountEntity account, PasswordRule rule, AdminPasswordEntity current)
        => rule.Hours > 0 && account.ViewedUtc is { } viewed && viewed >= current.CreatedUtc ? viewed.AddHours(rule.Hours) : null;

    /// <summary>In der Nacht nach dem Ablauf. War das Gerät da nicht online, holt es den Wechsel nach, sobald es wieder da ist.</summary>
    internal static DateTimeOffset? Regular(PasswordRule rule, AdminPasswordEntity current)
    {
        if (rule.Days == 0) return null;
        var date = TimeZoneInfo.ConvertTime((current.FromUtc ?? current.CreatedUtc).AddDays(rule.Days), TimeZoneInfo.Local).Date;
        // Je Gerät etwas versetzt, damit nicht alle zur selben Minute wechseln.
        var local = date.AddMinutes(30 + current.AgentId.ToByteArray()[^1]);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <param name="user">Gesetzt: Jemand wartet auf das Ergebnis, dann wechselt Bastion auch, wenn das Konto gerade angemeldet ist.</param>
    /// <returns>null = gewechselt oder nichts zu tun, sonst warum nicht.</returns>
    public async Task<string?> RunAsync(Guid agentId, string? user, CancellationToken ct)
    {
        if (!_busy.TryAdd(agentId, 0)) return "Der Wechsel läuft gerade schon.";
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agentId && a.RemovalRequestedUtc == null, ct);
            var rule = (await rules.ForAsync(db, agentId, ct)).Rule;
            if (agent is null || !rule.Enabled) return "Für dieses Gerät sind die Admin-Kennwörter nicht eingeschaltet.";
            var account = await db.AdminAccounts.FirstOrDefaultAsync(a => a.AgentId == agentId, ct);
            if (account is null) db.AdminAccounts.Add(account = new AdminAccountEntity { AgentId = agentId, State = AccountStates.New });
            if (user is not null) account.RequestedBy = user;
            var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
            var error = await ChangeAsync(db, audit, agent, rule, account, force: account.RequestedBy is not null, ct);
            return error;
        }
        finally { _busy.TryRemove(agentId, out _); }
    }

    private async Task<string?> ChangeAsync(BastionDbContext db, AuditLog audit, AgentEntity agent, PasswordRule rule, AdminAccountEntity account, bool force, CancellationToken ct)
    {
        async Task<string> StopAsync(string state, string message)
        {
            if (state == AccountStates.Failed && (account.State != state || account.Message != message)) await audit.WriteAsAsync(null, AuditLog.SystemActor, "adminpassword.failed", agent, account.Account, ct, message);
            (account.State, account.Message) = (state, message);
            if (state is not AccountStates.Waiting) account.RequestedBy = null;
            await db.SaveChangesAsync(CancellationToken.None);
            return message;
        }

        var name = rule.AccountFor(agent.OsPlatform);
        account.Account = name;
        account.AttemptUtc = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        if (!AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.AdminAccountMinVersion)) return await StopAsync(AccountStates.OldAgent, $"Braucht Agent {AgentFeatures.AdminAccountMinVersion} oder neuer.");
        if (!vault.Ready) return await StopAsync(AccountStates.Failed, vault.Problem!);

        var args = new Dictionary<string, string> { ["op"] = "check", ["account"] = name, ["existing"] = rule.UsesExisting(agent.OsPlatform) ? "1" : "0" };
        var answer = await actions.RunAsync(agent.Id, AgentActions.AdminAccount, args, account.RequestedBy ?? AuditLog.SystemActor, ct);
        // Vor dem Wechsel ist noch nichts passiert, ein Gerät ohne Antwort ist hier kein offener Wechsel.
        if (Parse(answer) is not { } check) return answer.Ok ? "Die Antwort des Geräts ist unlesbar." : answer.Message;
        account.CheckedUtc = time.GetUtcNow();
        if (Refused(check, name) is { } refused) return await StopAsync(refused.State, refused.Message);

        var passwords = await db.AdminPasswords.Where(p => p.AgentId == agent.Id && p.RemovedUtc == null && p.State != PasswordStates.Old).ToListAsync(ct);
        var current = passwords.FirstOrDefault(p => p.State == PasswordStates.Current);
        var pending = passwords.FirstOrDefault(p => p.State == PasswordStates.Pending);
        if (pending is not null && check.Stamp == pending.Id.ToString())
        {
            // Der Wechsel hatte geklappt, nur die Bestätigung kam nicht an.
            await CommitAsync();
            return null;
        }
        // Hat inzwischen jemand ein anderes Konto eingestellt, passt das offene Kennwort zu keinem mehr.
        if (pending is not null && !pending.Account.Equals(name, StringComparison.OrdinalIgnoreCase)) { Close(pending, AccountReason); pending = null; }
        // Der letzte offene Wechsel ließ sich nicht mehr entschlüsseln: Dann hilft nur ein neues.
        if (pending is not null && vault.Reveal(agent.Id, pending.Secret) is null) { Close(pending, KeyReason); pending = null; }

        var reason = pending?.Reason ?? Reason(account, rule, passwords.Where(p => p.State == PasswordStates.Current).ToList(), agent.OsPlatform, time.GetUtcNow());
        if (reason is null && current is not null && check.Stamp != current.Id.ToString()) reason = RestoredReason;
        if (reason is null)
        {
            (account.State, account.Message) = (AccountStates.Ok, null);
            await db.SaveChangesAsync(CancellationToken.None);
            return null;
        }
        if (check.LoggedOn && !force) return await StopAsync(AccountStates.Waiting, "Das Konto ist gerade angemeldet. Der Wechsel wartet bis zur Abmeldung.");

        var password = pending is null ? PasswordVault.NewPassword(rule.Length) : vault.Reveal(agent.Id, pending.Secret)!;
        if (pending is null)
            db.AdminPasswords.Add(pending = new AdminPasswordEntity { Id = Guid.CreateVersion7(), AgentId = agent.Id, Account = name, Secret = vault.Protect(agent.Id, password), State = PasswordStates.Pending, Reason = reason, CreatedUtc = time.GetUtcNow() });
        // Erst sichern, dann senden. Ab hier läuft es auch zu Ende, wenn der Benutzer die Seite schließt.
        await db.SaveChangesAsync(ct);
        args["op"] = "set"; args["id"] = pending.Id.ToString(); args["password"] = password;
        if (current is not null && current.Account == name && vault.Reveal(agent.Id, current.Secret) is { } old) args["old"] = old;
        answer = await actions.RunAsync(agent.Id, AgentActions.AdminAccount, args, account.RequestedBy ?? AuditLog.SystemActor, CancellationToken.None);
        if (Parse(answer) is not { } reply)
        {
            (account.State, account.Message) = (AccountStates.Ok, null);
            await db.SaveChangesAsync(CancellationToken.None);
            return "Das Gerät hat den Wechsel nicht bestätigt. Sobald es wieder antwortet, schließt Bastion ihn mit demselben Kennwort ab.";
        }
        if (reply.Changed) await CommitAsync(reply.State == AdminAccountStates.Ok ? null : reply.Message);
        else
        {
            // Das Gerät sagt selbst, dass nichts passiert ist. Das neue Kennwort hat also nie gegolten.
            db.AdminPasswords.Remove(pending);
            var (state, message) = Refused(reply, name) ?? (AccountStates.Failed, reply.Message ?? "Das Gerät hat das Kennwort nicht gewechselt.");
            return await StopAsync(state, message);
        }
        return reply.State == AdminAccountStates.Ok ? null : reply.Message;

        async Task CommitAsync(string? problem = null)
        {
            var now = time.GetUtcNow();
            if (current is not null) Close(current, pending!.Reason, now);
            (pending!.State, pending.FromUtc) = (PasswordStates.Current, now);
            (account.State, account.Message, account.RequestedBy) = (problem is null ? AccountStates.Ok : AccountStates.Failed, problem, null);
            await db.SaveChangesAsync(CancellationToken.None);
            await audit.WriteAsAsync(null, AuditLog.SystemActor, "adminpassword.change", agent, $"{name}: {pending.Reason}", CancellationToken.None, problem);
        }
        void Close(AdminPasswordEntity p, string why, DateTimeOffset? at = null) => (p.State, p.ToUtc, p.EndReason) = (PasswordStates.Old, at ?? time.GetUtcNow(), why);
    }

    private static AdminAccountReply? Parse(AgentActionResult result)
    {
        if (!result.Ok || result.Output is null) return null;
        try { return JsonSerializer.Deserialize<AdminAccountReply>(result.Output, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }

    private static (string State, string Message)? Refused(AdminAccountReply reply, string account) => reply.State switch
    {
        AdminAccountStates.Ok => null,
        AdminAccountStates.DomainController => (AccountStates.DomainController, "Domänencontroller haben keine lokalen Konten."),
        AdminAccountStates.Laps => (AccountStates.Laps, "Windows LAPS verwaltet die Kennwörter auf diesem Gerät schon."),
        AdminAccountStates.Missing => (AccountStates.Failed, $"Das Konto „{account}“ gibt es am Gerät nicht."),
        AdminAccountStates.InUse => (AccountStates.Failed, $"Das Konto „{account}“ wird noch verwendet: {reply.Message}. Bastion ändert es deshalb nicht."),
        _ => (AccountStates.Failed, reply.Message ?? "Das Gerät hat einen Fehler gemeldet."),
    };

    /// <summary>„Jetzt wechseln“: gleich, wenn das Gerät online ist, sonst beim nächsten Verbinden.</summary>
    public async Task<(bool Ok, string Message)> RequestAsync(BastionDbContext db, Guid agentId, string user, CancellationToken ct)
    {
        if (!tracker.IsConnected(agentId))
        {
            var count = await db.AdminAccounts.Where(a => a.AgentId == agentId && a.State != AccountStates.Off).ExecuteUpdateAsync(s => s.SetProperty(a => a.RequestedBy, user), ct);
            return count == 0 ? (false, "Für dieses Gerät gibt es noch kein verwaltetes Konto.") : (true, "Das Gerät ist offline. Bastion wechselt das Kennwort, sobald es wieder da ist.");
        }
        return await RunAsync(agentId, user, ct) is { } problem ? (false, problem) : (true, "Kennwort gewechselt.");
    }
}
