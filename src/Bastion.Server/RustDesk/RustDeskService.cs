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

    /// <summary>
    /// Was für ein Gerät gilt, ohne Passwort. Hat dort niemand RustDesk installieren lassen, soll der Agent nur nachsehen, ob es schon da ist:
    /// Dafür dient Existing, denn dabei ändert er nichts und meldet ID und Version (<see cref="Seen"/>).
    /// </summary>
    internal static string ModeFor(RustDeskRule rule, string access, RustDeskDeviceEntity? row) => row?.Choice switch
    {
        _ when access == RustDeskRule.Off || row?.Removing == true => RustDeskMode.Off,
        Leave => RustDeskMode.Off,
        UseExisting => RustDeskMode.Existing,
        TakeOver => rule.Complete ? RustDeskMode.Managed : RustDeskMode.Off,
        _ when row?.Wanted != true => RustDeskMode.Existing,
        _ => rule.Complete ? RustDeskMode.Managed : RustDeskMode.Off,
    };

    /// <summary>Übersetzt die Antwort auf bloßes Nachsehen: vorhanden oder nicht da.</summary>
    internal static RustDeskStatusDto Seen(RustDeskDeviceEntity? row, RustDeskStatusDto status) => row is { Wanted: true } or { Removing: true } or { Choice: not null } || status.Own ? status : status.State switch
    {
        RustDeskState.Ready => status with { State = RustDeskState.Present },
        RustDeskState.Failed => new(RustDeskState.Off),
        _ => status,
    };

    /// <summary>Warum sich RustDesk über Bastion hier nicht installieren lässt, sonst null.</summary>
    public string? InstallProblem(AgentEntity agent, RustDeskDeviceEntity? row)
    {
        var rule = RuleFor(agent);
        if (RustDeskPackages.For(agent.OsPlatform, agent.Architecture).Count == 0) return "Für dieses Gerät gibt es kein RustDesk.";
        if (!Supports(agent)) return $"Dafür braucht das Gerät mindestens Agent {RustDeskPackages.AgentMinVersion}.";
        if (rule.AccessFor(agent, row?.Access) == RustDeskRule.Off) return "RustDesk ist für dieses Gerät aus.";
        if (!rule.Complete) return "In den Einstellungen fehlen Adresse oder Schlüssel des RustDesk-Servers.";
        return row is { Removing: false } && (row.Wanted || row.Choice is not null || row.State == RustDeskState.Present) ? "RustDesk ist hier schon installiert." : null;
    }

    /// <summary>Merkt die Installation vor. Verbundene Geräte beginnen nach <see cref="PushAsync"/>, alle anderen beim nächsten Verbinden.</summary>
    public static void Install(RustDeskDeviceEntity row) => (row.Wanted, row.Removing, row.State, row.Message) = (true, false, null, null);

    /// <summary>Entfernt, was Bastion installiert hat. Das Passwort gilt danach nirgends mehr.</summary>
    public static void Remove(RustDeskDeviceEntity row) => (row.Wanted, row.Removing, row.Secret, row.State, row.Message) = (false, true, null, null, null);

    /// <summary>Vorgabe für ein Gerät; null, wenn sein Agent RustDesk nicht kann. Erzeugt beim ersten unbeaufsichtigten Zugriff das Passwort.</summary>
    public async Task<RustDeskConfigDto?> ForAsync(BastionDbContext db, Guid agentId, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().Include(a => a.Site).ThenInclude(s => s!.Customer).FirstOrDefaultAsync(a => a.Id == agentId, ct);
        if (agent is null || !Supports(agent)) return null;
        var row = await db.RustDeskDevices.AsNoTracking().FirstOrDefaultAsync(r => r.AgentId == agentId, ct);
        var rule = RuleFor(agent);
        var access = rule.AccessFor(agent, row?.Access);
        var mode = ModeFor(rule, access, row);
        // Ausgeschaltet heißt entfernt. Beim Wiedereinschalten soll RustDesk nicht von selbst zurückkommen.
        if (access == RustDeskRule.Off && row is { Wanted: true })
            await db.RustDeskDevices.Where(r => r.AgentId == agentId).ExecuteUpdateAsync(s => s.SetProperty(r => r.Wanted, false).SetProperty(r => r.Removing, true), ct);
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
        await db.Database.ExecuteSqlAsync($"INSERT INTO rustdesk_devices (agent_id, own, wanted, removing) VALUES ({agentId}, false, false, false) ON CONFLICT DO NOTHING", ct);
        return await db.RustDeskDevices.FirstAsync(r => r.AgentId == agentId, ct);
    }

    /// <summary>Gibt Änderungen gleich an die verbundenen Agents weiter, alle anderen bekommen sie beim nächsten Verbinden.</summary>
    public async Task PushAsync(BastionDbContext db, IQueryable<AgentEntity> agents, CancellationToken ct)
    {
        var ids = await agents.Select(a => a.Id).ToListAsync(ct);
        foreach (var id in ids.Where(tracker.IsConnected))
            if (await ForAsync(db, id, ct) is { } config) await hub.Clients.Group(AgentHub.GroupFor(id)).ConfigureRustDesk(config);
    }

    /// <summary>Speichert die Meldung eines Agents. true, wenn er danach eine neue Vorgabe braucht, weil er mit dem Zurücknehmen fertig ist.</summary>
    public static async Task<bool> ReportAsync(BastionDbContext db, Guid agentId, RustDeskStatusDto status, CancellationToken ct)
    {
        if (!RustDeskState.All.Contains(status.State)) return false;
        static string? Clip(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Length <= max ? s : s[..max];
        // Auf Geräten ohne RustDesk entsteht so keine Zeile.
        var row = await db.RustDeskDevices.FirstOrDefaultAsync(r => r.AgentId == agentId, ct);
        status = Seen(row, status);
        if (status.State == RustDeskState.Off && row is null) return false;
        row ??= await RowAsync(db, agentId, ct);
        var released = row.Removing && status.State == RustDeskState.Off;
        if (released) row.Removing = false;
        row.State = status.State;
        row.Version = Clip(status.Version, 32);
        row.Own = status.Own;
        row.Message = Clip(status.Message, 500);
        row.ReportedUtc = DateTimeOffset.UtcNow;
        // Während der Installation und nach einem Fehler bleibt die zuletzt bekannte ID stehen.
        if (Id(status.Id) is { } id || status.State == RustDeskState.Off) row.RustDeskId = Id(status.Id);
        await db.SaveChangesAsync(ct);
        return released;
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
