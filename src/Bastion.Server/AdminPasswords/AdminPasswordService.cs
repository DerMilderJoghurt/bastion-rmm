using Bastion.Server.Assignments;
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
public sealed class AdminPasswordService(IServiceScopeFactory scopes, PasswordRules rules, PasswordVault vault, ScheduleZones zones, AgentActionService actions, AgentConnectionTracker tracker,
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
        List<Guid> due = [], release = [];
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var accounts = await db.AdminAccounts.ToDictionaryAsync(a => a.AgentId, ct);
            if (!rules.Any && accounts.Values.All(a => a.State == AccountStates.Off && !IsRestricted(a.Access))) return;
            var effective = await rules.ResolveAsync(db, db.Agents.Where(a => a.RemovalRequestedUtc == null && a.SmallJson == null), ct);
            var passwords = (await db.AdminPasswords.AsNoTracking().Where(p => p.RemovedUtc == null && p.State != PasswordStates.Old).ToListAsync(ct)).ToLookup(p => p.AgentId);
            var platforms = await db.Agents.Select(a => new { a.Id, a.OsPlatform, a.AgentVersion }).ToDictionaryAsync(a => a.Id, a => (a.OsPlatform, a.AgentVersion), ct);
            foreach (var (id, rule) in effective)
            {
                var account = accounts.GetValueOrDefault(id);
                if (!rule.Rule.Enabled)
                {
                    // Das Konto bleibt am Gerät und sein letztes Kennwort hier, es wechselt nur nicht mehr.
                    if (account is { State: not AccountStates.Off }) { account.State = AccountStates.Off; account.Message = null; account.RequestedBy = null; }
                    // Ohne Regel gibt niemand das Konto mehr frei, also muss es benutzbar sein.
                    if (account is not null && IsRestricted(account.Access) && tracker.IsConnected(id)) release.Add(id);
                    continue;
                }
                if (account is null) db.AdminAccounts.Add(account = new AdminAccountEntity { AgentId = id, State = AccountStates.New });
                if (tracker.IsConnected(id) && platforms.TryGetValue(id, out var device) && Wants(account, rule.Rule, [.. passwords[id]], device.OsPlatform, device.AgentVersion, time.GetUtcNow())) due.Add(id);
            }
            await db.SaveChangesAsync(ct);
        }
        await System.Threading.Tasks.Parallel.ForEachAsync(release, new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = ct }, async (id, token) =>
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            if (await db.AdminAccounts.FirstOrDefaultAsync(a => a.AgentId == id, token) is { } account) { await ReleaseAsync(account, token); await db.SaveChangesAsync(CancellationToken.None); }
        });
        await System.Threading.Tasks.Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = ct }, async (id, token) =>
        {
            try { await RunAsync(id, null, token); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Admin-Kennwort von {AgentId} nicht gewechselt", id); }
        });
    }

    /// <summary>Lohnt es sich, das Gerät jetzt zu fragen?</summary>
    internal bool Wants(AdminAccountEntity account, PasswordRule rule, IReadOnlyList<AdminPasswordEntity> passwords, string platform, string? agentVersion, DateTimeOffset now)
    {
        var pause = account.State switch
        {
            _ when passwords.Any(p => p.State == PasswordStates.Pending) && account.State != AccountStates.Failed => RetryOpen,
            AccountStates.Failed => RetryFailed, AccountStates.Waiting or AccountStates.OldAgent => RetryWaiting, AccountStates.New => RetryOpen, AccountStates.DomainController or AccountStates.Laps => CheckEvery, _ => TimeSpan.Zero,
        };
        if (account.RequestedBy is null && account.AttemptUtc is { } last && now - last < pause) return false;
        return Reason(account, rule, passwords, platform, now) is not null || account.CheckedUtc is null || now - account.CheckedUtc >= CheckEvery
            || AccessKey(rule, platform, agentVersion) is { } key && key != account.Access
            // Freigegeben, während das Gerät offline war.
            || account.OpenUntilUtc > now && rule.Restricted(platform) && (account.Active == false || account.Hidden);
    }

    /// <summary>Name und Freigabe des eigenen Kontos, so wie das Gerät sie übernehmen soll. null, wenn es das nicht kann oder ein vorhandenes Konto gilt.</summary>
    internal static string? AccessKey(PasswordRule rule, string platform, string? agentVersion)
        => rule.UsesExisting(platform) || !AgentFeatures.Supports(agentVersion, AgentFeatures.AdminAccessMinVersion) ? null
            : $"{rule.AccountFor(platform)}|{(rule.Hide ? 1 : 0)}|{(rule.OnDemand ? 1 : 0)}|{rule.OfflineMinutes}";
    private static bool IsRestricted(string access) => access.Split('|') is [_, var hide, var demand, _] && (hide == "1" || demand == "1");

    /// <summary>Das Konto, dessen Kennwort gelten soll. Konnte das Gerät es nicht umbenennen, ist das weiter der alte Name.</summary>
    private static string Expected(AdminAccountEntity account, PasswordRule rule, string platform)
        => rule.AccountFor(platform) is var name && !rule.UsesExisting(platform) && account.KeptFor == name ? account.Account : name;

    /// <summary>Warum das Kennwort jetzt zu wechseln ist; null = noch nicht.</summary>
    internal string? Reason(AdminAccountEntity account, PasswordRule rule, IReadOnlyList<AdminPasswordEntity> passwords, string platform, DateTimeOffset now)
    {
        if (passwords.FirstOrDefault(p => p.State == PasswordStates.Pending) is { } pending) return pending.Reason;
        if (account.RequestedBy is { } user) return ByHand(user);
        if (passwords.FirstOrDefault(p => p.State == PasswordStates.Current) is not { } current) return FirstReason;
        if (!current.Account.Equals(Expected(account, rule, platform), StringComparison.OrdinalIgnoreCase)) return AccountReason;
        if (vault.Ready && vault.Reveal(current.AgentId, current.Secret) is null) return KeyReason;
        if (AfterView(account, rule, current) is { } viewed && viewed <= now) return $"Angesehen von {account.ViewedBy}";
        // Solange jemand damit arbeiten will, bleibt es gültig.
        if (account.OpenUntilUtc > now) return null;
        return Regular(rule, current, zones.Of(current.AgentId)) is { } regular && regular <= now ? rule.Days == 1 ? "1 Tag vorbei" : $"{rule.Days} Tage vorbei" : null;
    }

    public static string ByHand(string user) => $"Von Hand durch {user}";

    /// <summary>So lange gilt ein Kennwort bei „Sofort“ noch, wenn das Fenster einfach verschwindet, und höchstens, wenn es offen bleibt.</summary>
    internal static readonly TimeSpan HoldFor = TimeSpan.FromMinutes(15), HoldMax = TimeSpan.FromHours(8);

    internal static DateTimeOffset? AfterView(AdminAccountEntity account, PasswordRule rule, AdminPasswordEntity current)
    {
        if (rule.Hours == 0 || account.ViewedUtc is not { } viewed || viewed < current.CreatedUtc) return null;
        var due = rule.Hours > 0 ? viewed.AddHours(rule.Hours) : account.HeldUntilUtc is { } held && held >= viewed ? held < viewed + HoldMax ? held : viewed + HoldMax : viewed + HoldFor;
        // Ist das Konto für eine Zeit freigegeben, soll das Kennwort auch so lange gelten.
        return account.OpenUntilUtc is { } open && open > due ? open : due;
    }

    /// <summary>In der Nacht nach dem Ablauf. War das Gerät da nicht online, holt es den Wechsel nach, sobald es wieder da ist.</summary>
    internal static DateTimeOffset? Regular(PasswordRule rule, AdminPasswordEntity current, TimeZoneInfo? zone = null)
    {
        if (rule.Days == 0) return null;
        var date = TimeZoneInfo.ConvertTime((current.FromUtc ?? current.CreatedUtc).AddDays(rule.Days), zone ??= TimeZoneInfo.Local).Date;
        // Je Gerät etwas versetzt, damit nicht alle zur selben Minute wechseln.
        var local = date.AddMinutes(30 + current.AgentId.ToByteArray()[^1]);
        return ScheduleZones.ToUtc(local, zone);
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

        string wanted = rule.AccountFor(agent.OsPlatform), name = wanted;
        var own = !rule.UsesExisting(agent.OsPlatform);
        var access = AccessKey(rule, agent.OsPlatform, agent.AgentVersion);
        if (own && access is null)
        {
            // Ein älterer Agent kennt nur diesen einen Namen.
            name = AdminAccountStates.OwnAccount;
            (account.KeptFor, account.Note) = name == wanted ? (null, null) : (wanted, $"Das Konto heißt noch „{name}“. Umbenennen braucht Agent {AgentFeatures.AdminAccessMinVersion} oder neuer.");
        }
        if (!own && IsRestricted(account.Access)) await ReleaseAsync(account, ct);
        // Bis das Gerät antwortet, heißt ein eigenes Konto so wie zuletzt.
        if (access is null || account.Account.Length == 0) account.Account = name;
        account.AttemptUtc = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        if (!AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.AdminAccountMinVersion)) return await StopAsync(AccountStates.OldAgent, $"Braucht Agent {AgentFeatures.AdminAccountMinVersion} oder neuer.");
        if (!vault.Ready) return await StopAsync(AccountStates.Failed, vault.Problem!);

        var args = new Dictionary<string, string> { ["op"] = "check", ["account"] = name, ["existing"] = own ? "0" : "1" };
        if (access is not null) AddAccess(args, account, rule.Hide, rule.OnDemand, rule.OfflineMinutes);
        var answer = await actions.RunAsync(agent.Id, AgentActions.AdminAccount, args, account.RequestedBy ?? AuditLog.SystemActor, ct);
        // Vor dem Wechsel ist noch nichts passiert, ein Gerät ohne Antwort ist hier kein offener Wechsel.
        if (Parse(answer) is not { } check) return answer.Ok ? "Die Antwort des Geräts ist unlesbar." : answer.Message;
        account.CheckedUtc = time.GetUtcNow();
        string? before = null;
        if (check.State == AdminAccountStates.Rename)
        {
            before = check.Account;
            if (check.LoggedOn && !force) return await StopAsync(AccountStates.Waiting, $"Das Konto „{before}“ ist gerade angemeldet. Bastion benennt es nach der Abmeldung in „{wanted}“ um.");
            args["op"] = "rename";
            answer = await actions.RunAsync(agent.Id, AgentActions.AdminAccount, args, account.RequestedBy ?? AuditLog.SystemActor, ct);
            if (Parse(answer) is not { } renamed) return answer.Ok ? "Die Antwort des Geräts ist unlesbar." : answer.Message;
            check = renamed;
        }
        if (Refused(check, name) is { } refused) return await StopAsync(refused.State, refused.Message);
        if (access is not null)
        {
            name = check.Account ?? wanted;
            (account.KeptFor, account.Note) = name.Equals(wanted, StringComparison.OrdinalIgnoreCase) ? (null, null) : (wanted, check.Message);
            (account.Identity, account.Access) = (check.Identity ?? account.Identity, access);
            Apply(account, check.Access);
        }
        account.Account = name;

        var passwords = await db.AdminPasswords.Where(p => p.AgentId == agent.Id && p.RemovedUtc == null && p.State != PasswordStates.Old).ToListAsync(ct);
        var current = passwords.FirstOrDefault(p => p.State == PasswordStates.Current);
        var pending = passwords.FirstOrDefault(p => p.State == PasswordStates.Pending);
        // Umbenannt: Das Kennwort gilt weiter, nur der Name ist neu. Das gilt auch, wenn die Antwort beim letzten Mal verloren ging.
        if (access is not null)
        {
            foreach (var p in passwords.Where(p => !p.Account.Equals(name, StringComparison.OrdinalIgnoreCase) && (p.Id.ToString() == check.Stamp || p.Account.Equals(before, StringComparison.OrdinalIgnoreCase))))
            {
                if (p.State == PasswordStates.Current) await audit.WriteAsAsync(null, AuditLog.SystemActor, "adminaccount.rename", agent, $"{p.Account} heißt jetzt {name}", CancellationToken.None);
                p.Account = name;
            }
        }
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
        args["op"] = "set"; args["account"] = access is null ? name : wanted; args["id"] = pending.Id.ToString(); args["password"] = password;
        if (current is not null && current.Account == name && vault.Reveal(agent.Id, current.Secret) is { } old) args["old"] = old;
        answer = await actions.RunAsync(agent.Id, AgentActions.AdminAccount, args, account.RequestedBy ?? AuditLog.SystemActor, CancellationToken.None);
        if (Parse(answer) is not { } reply)
        {
            (account.State, account.Message) = (AccountStates.Ok, null);
            await db.SaveChangesAsync(CancellationToken.None);
            return "Das Gerät hat den Wechsel nicht bestätigt. Sobald es wieder antwortet, schließt Bastion ihn mit demselben Kennwort ab.";
        }
        if (access is not null) { account.Identity = reply.Identity ?? account.Identity; Apply(account, reply.Access); }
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

    // ---- Freigabe des eigenen Kontos (ab 0.70.1) ----
    private void AddAccess(Dictionary<string, string> args, AdminAccountEntity account, bool hide, bool demand, int offline)
    {
        (args["identity"], args["known"]) = (account.Identity ?? "", account.Account);
        (args["hide"], args["demand"], args["offline"]) = (hide ? "1" : "0", demand ? "1" : "0", offline.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (account.OpenUntilUtc - time.GetUtcNow() is { } left && left > TimeSpan.Zero) args["open"] = Math.Ceiling(left.TotalMinutes).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void Apply(AdminAccountEntity account, AdminAccessDto? access)
    {
        if (access is not null) (account.Active, account.Hidden, account.Closing, account.AccessProblem) = (access.Active, access.Hidden, access.Closing, access.Problem);
    }

    /// <summary>Macht das eigene Konto dauerhaft benutzbar, weil Bastion es nicht mehr verwaltet.</summary>
    private async Task ReleaseAsync(AdminAccountEntity account, CancellationToken ct)
    {
        var args = new Dictionary<string, string> { ["op"] = "open", ["account"] = account.Access.Split('|')[0], ["existing"] = "0" };
        AddAccess(args, account, false, false, 0);
        if (Parse(await actions.RunAsync(account.AgentId, AgentActions.AdminAccount, args, AuditLog.SystemActor, ct)) is not { State: AdminAccountStates.Ok } reply) return;
        account.Access = "";
        Apply(account, reply.Access);
    }

    /// <summary>Gibt das Konto für eine Zeit frei. Ist das Gerät offline, gilt der Rest der Zeit, sobald es wieder da ist.</summary>
    public async Task<(bool Ok, string Message)> OpenAsync(BastionDbContext db, AuditLog audit, AgentEntity agent, int minutes, string reason, string user, CancellationToken ct)
    {
        var rule = (await rules.ForAsync(db, agent.Id, ct)).Rule;
        if (!rule.Enabled || !rule.Restricted(agent.OsPlatform) || minutes is < PasswordRule.MinMinutes or > PasswordRule.MaxOpen) return (false, "Dieses Konto muss niemand freigeben.");
        if (AccessKey(rule, agent.OsPlatform, agent.AgentVersion) is null) return (true, "");
        if (await db.AdminAccounts.FirstOrDefaultAsync(a => a.AgentId == agent.Id, ct) is not { } account) return (false, "Für dieses Gerät gibt es noch kein verwaltetes Konto.");
        var until = time.GetUtcNow().AddMinutes(minutes);
        if (account.OpenUntilUtc is null || account.OpenUntilUtc < until) account.OpenUntilUtc = until;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("adminaccount.open", agent, $"{account.Account}, {PasswordRule.MinutesText(minutes)}{(reason.Length > 0 ? $", Grund: {reason}" : "")}", ct);
        if (!tracker.IsConnected(agent.Id)) return (false, "Das Gerät ist offline. Freigeben kann Bastion das Konto erst, wenn es wieder da ist.");
        var args = new Dictionary<string, string> { ["op"] = "open", ["account"] = rule.AccountFor(agent.OsPlatform), ["existing"] = "0" };
        AddAccess(args, account, rule.Hide, rule.OnDemand, rule.OfflineMinutes);
        // Ab hier auch dann zu Ende, wenn der Benutzer das Fenster schließt.
        var answer = await actions.RunAsync(agent.Id, AgentActions.AdminAccount, args, user, CancellationToken.None);
        if (Parse(answer) is not { } reply) return (false, answer.Ok ? "Die Antwort des Geräts ist unlesbar." : answer.Message);
        if (reply.State != AdminAccountStates.Ok) return (false, Refused(reply, account.Account)?.Message ?? "Das Gerät hat einen Fehler gemeldet.");
        Apply(account, reply.Access);
        await db.SaveChangesAsync(CancellationToken.None);
        return reply.Access is null ? (false, "Das Konto gibt es am Gerät noch nicht.") : reply.Access.Problem is { } problem ? (false, problem) : (true, "");
    }

    /// <summary>Der Agent hat selbst etwas umgestellt, vielleicht schon vor Stunden ohne Verbindung.</summary>
    public static async Task ReportAccessAsync(BastionDbContext db, AuditLog audit, AgentEntity agent, AdminAccessDto access)
    {
        if (await db.AdminAccounts.FirstOrDefaultAsync(a => a.AgentId == agent.Id) is not { } account) return;
        Apply(account, access with { Problem = access.Problem is { Length: > 500 } long_ ? long_[..500] : access.Problem });
        await db.SaveChangesAsync();
        foreach (var e in (access.Events ?? []).Take(50))
        {
            var at = e.AtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
            (string Action, string Text)? entry = e.Kind switch
            {
                AdminAccessEvents.OfflineOpen => ("adminaccount.offline", $"{account.Account}, am {at} ohne Verbindung zum Server freigegeben"),
                AdminAccessEvents.OfflineClosed => ("adminaccount.closed", $"{account.Account}, am {at} nach dem Wiederverbinden"),
                AdminAccessEvents.Closed => ("adminaccount.closed", $"{account.Account}, am {at} nach Ablauf der Zeit"),
                _ => null,
            };
            if (entry is { } found) await audit.WriteAsAsync(null, AuditLog.SystemActor, found.Action, agent, found.Text, CancellationToken.None);
        }
    }

    // ---- „Sofort“: Das Kennwort gilt, solange das Fenster damit offen ist ----
    private readonly ConcurrentDictionary<(Guid Agent, Guid View), DateTimeOffset> _views = new();

    /// <param name="open">false: Das Fenster ist zu.</param>
    public async Task HoldAsync(BastionDbContext db, Guid agentId, Guid view, bool open, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (open) _views[(agentId, view)] = now + HoldFor; else _views.TryRemove((agentId, view), out _);
        foreach (var (key, until) in _views) if (until < now) _views.TryRemove(key, out _);
        // Sieht es gerade noch jemand anderes an, wartet der Wechsel auf beide.
        var held = _views.Where(v => v.Key.Agent == agentId).Select(v => v.Value).DefaultIfEmpty(now).Max();
        await db.AdminAccounts.Where(a => a.AgentId == agentId).ExecuteUpdateAsync(s => s.SetProperty(a => a.HeldUntilUtc, held), ct);
        if (!open) Wake();
    }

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
