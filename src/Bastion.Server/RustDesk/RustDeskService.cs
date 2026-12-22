using System.Collections.Concurrent;
using System.Security.Cryptography;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.RustDesk;

/// <summary>RustDesk als zweite Fernwartung (ab 0.62.0): Einstellungen, Vorgaben an die Agents, Passwörter und der Link zum Verbinden.</summary>
public sealed class RustDeskService(IDataProtectionProvider dataProtection, AgentConnectionTracker tracker, IHubContext<AgentHub, IAgentHubClient> hub)
{
    private const string SettingKey = "rustdesk";
    public const string TakeOver = "takeover", UseExisting = "existing", Leave = "leave";

    private readonly IDataProtector _protector = dataProtection.CreateProtector("Bastion.RustDesk.Password.v1");
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _locks = new();
    private volatile RustDeskRule _global = new();
    public RustDeskRule Global => _global;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
        => _global = RustDeskRule.Parse(await db.Settings.AsNoTracking().Where(s => s.Key == SettingKey).Select(s => s.Value).FirstOrDefaultAsync(ct)) ?? new();

    public async Task SaveAsync(BastionDbContext db, RustDeskRule rule, CancellationToken ct)
    {
        rule = rule.Clean();
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == SettingKey, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = SettingKey });
        row.Value = rule.ToJson();
        await db.SaveChangesAsync(ct);
        _global = rule;
    }

    /// <summary>Regel des Geräts; der Standort samt Kunde muss geladen sein.</summary>
    public RustDeskRule RuleFor(AgentEntity agent) => RustDeskRule.Parse(agent.Site?.Customer?.RustDeskJson) ?? Global;

    public static bool Supports(AgentEntity agent)
        => AgentFeatures.Supports(agent.AgentVersion, RustDeskPackages.AgentMinVersion) && RustDeskPackages.For(agent.OsPlatform, agent.Architecture).Count > 0;

    // ---- Passwörter ----

    // An Gerät und Art gebunden: In eine andere Zeile kopiert, lässt sich der Wert nicht lesen.
    private IDataProtector For(Guid agentId, string kind) => _protector.CreateProtector(agentId.ToString("N"), kind);

    private string? Read(Guid agentId, string kind, string? secret)
    {
        if (secret is null) return null;
        try { return For(agentId, kind).Unprotect(secret); }
        catch (CryptographicException) { return null; }
    }

    public string? PasswordOf(RustDeskDeviceEntity row) => Read(row.AgentId, "own", row.Secret);
    public string? ExistingPasswordOf(RustDeskDeviceEntity row) => Read(row.AgentId, "existing", row.ExistingSecret);
    public void SetExistingPassword(RustDeskDeviceEntity row, string? password)
        => row.ExistingSecret = string.IsNullOrEmpty(password) ? null : For(row.AgentId, "existing").Protect(password);

    /// <summary>Ohne leicht verwechselbare Zeichen, falls es doch jemand abtippt.</summary>
    internal static string NewPassword() => RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789", 20);

    // ---- Vorgaben an die Agents ----

    /// <summary>Was für ein Gerät gilt, ohne Passwort. Existing nur, wenn RustDesk hier überhaupt benutzt wird.</summary>
    internal static string ModeFor(RustDeskRule rule, string access, string? choice) => choice switch
    {
        _ when access == RustDeskRule.Off => RustDeskMode.Off,
        Leave => RustDeskMode.Off,
        UseExisting => RustDeskMode.Existing,
        _ => rule.Complete ? RustDeskMode.Managed : RustDeskMode.Off,
    };

    /// <summary>Vorgabe für ein Gerät; null, wenn sein Agent RustDesk nicht kann. Erzeugt beim ersten unbeaufsichtigten Zugriff das Passwort.</summary>
    public async Task<RustDeskConfigDto?> ForAsync(BastionDbContext db, Guid agentId, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().Include(a => a.Site).ThenInclude(s => s!.Customer).FirstOrDefaultAsync(a => a.Id == agentId, ct);
        if (agent is null || !Supports(agent)) return null;
        var row = await db.RustDeskDevices.AsNoTracking().FirstOrDefaultAsync(r => r.AgentId == agentId, ct);
        var rule = RuleFor(agent);
        var access = rule.AccessFor(agent, row?.Access);
        var mode = ModeFor(rule, access, row?.Choice);
        if (mode != RustDeskMode.Managed) return new(mode);
        var unattended = access == RustDeskRule.Unattended;
        return new(mode, unattended, rule.Official ? null : rule.Host, rule.Official ? null : rule.Key, unattended ? await PasswordAsync(db, agentId, ct) : null,
            row?.Choice == TakeOver, RustDeskPackages.Version, RustDeskPackages.For(agent.OsPlatform, agent.Architecture));
    }

    private async Task<string> PasswordAsync(BastionDbContext db, Guid agentId, CancellationToken ct)
    {
        // Zwei gleichzeitige Vorgaben dürfen nicht zwei Passwörter erzeugen.
        var gate = _locks.GetOrAdd(agentId, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var row = await RowAsync(db, agentId, ct);
            if (PasswordOf(row) is { } known) return known;
            var password = NewPassword();
            row.Secret = For(agentId, "own").Protect(password);
            await db.SaveChangesAsync(ct);
            return password;
        }
        finally { gate.Release(); }
    }

    /// <summary>Zeile des Geräts zum Ändern, neu angelegt, falls es noch keine gibt.</summary>
    public static async Task<RustDeskDeviceEntity> RowAsync(BastionDbContext db, Guid agentId, CancellationToken ct)
    {
        // ON CONFLICT, weil Meldung des Agents und Klick in der Oberfläche zusammentreffen können.
        await db.Database.ExecuteSqlAsync($"INSERT INTO rustdesk_devices (agent_id, own) VALUES ({agentId}, false) ON CONFLICT DO NOTHING", ct);
        return await db.RustDeskDevices.FirstAsync(r => r.AgentId == agentId, ct);
    }

    /// <summary>Gibt Änderungen gleich an die verbundenen Agents weiter, alle anderen bekommen sie beim nächsten Verbinden.</summary>
    public async Task PushAsync(BastionDbContext db, IQueryable<AgentEntity> agents, CancellationToken ct)
    {
        var ids = await agents.Select(a => a.Id).ToListAsync(ct);
        foreach (var id in ids.Where(tracker.IsConnected))
            if (await ForAsync(db, id, ct) is { } config) await hub.Clients.Group(AgentHub.GroupFor(id)).ConfigureRustDesk(config);
    }

    public static async Task ReportAsync(BastionDbContext db, Guid agentId, RustDeskStatusDto status, CancellationToken ct)
    {
        if (!RustDeskState.All.Contains(status.State)) return;
        static string? Clip(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Length <= max ? s : s[..max];
        // Auf Geräten ohne RustDesk entsteht so keine Zeile.
        if (status.State == RustDeskState.Off && !await db.RustDeskDevices.AnyAsync(r => r.AgentId == agentId, ct)) return;
        var row = await RowAsync(db, agentId, ct);
        row.State = status.State;
        row.Version = Clip(status.Version, 32);
        row.Own = status.Own;
        row.Message = Clip(status.Message, 500);
        row.ReportedUtc = DateTimeOffset.UtcNow;
        // Während der Installation und nach einem Fehler bleibt die zuletzt bekannte ID stehen.
        if (Id(status.Id) is { } id || status.State == RustDeskState.Off) row.RustDeskId = Id(status.Id);
        await db.SaveChangesAsync(ct);
    }

    private static string? Id(string? value) => value is { Length: > 0 and <= 32 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') ? value : null;

    // ---- Verbinden ----

    /// <summary>
    /// Link, der RustDesk auf dem PC des Technikers öffnet. Beim eigenen Server stehen Adresse und Schlüssel mit darin,
    /// der PC selbst braucht also keine Einstellung.
    /// </summary>
    public static string Link(string id, RustDeskRule? server, string? password, bool ask)
    {
        var query = new List<string>();
        if (server is { Official: false })
        {
            id += "@" + server.Host;
            query.Add("key=" + Uri.EscapeDataString(server.Key));
        }
        if (ask) query.Add("request-approval=true");
        else if (!string.IsNullOrEmpty(password)) query.Add("password=" + Uri.EscapeDataString(password));
        return "rustdesk://connect/" + id + (query.Count > 0 ? "?" + string.Join('&', query) : "");
    }
}
