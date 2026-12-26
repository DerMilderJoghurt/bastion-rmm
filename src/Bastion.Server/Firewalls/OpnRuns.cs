using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Firewalls;

/// <summary>Aufträge an mehrere Firewalls (ab 0.85.0): Einträge aus einer Vorlage oder Updates, in Wellen nacheinander.</summary>
public sealed class OpnRuns(IServiceScopeFactory scopeFactory, OpnChanges changes, OpnReader reader, ConfigBackups backups, AgentActionService actions, AgentConnectionTracker tracker, IDataProtectionProvider protection, TimeProvider clock, ILogger<OpnRuns> logger)
    : WaveRuns<FirewallRunEntity>(scopeFactory, protection.CreateProtector("Bastion.OPNsense.Run.v1"), clock, logger)
{
    public const string Update = "update", Template = "template";
    /// <summary>Kennung der nächsten Hauptversion in der Liste der Updates (pkgs/opnsense.go).</summary>
    public const string Major = "opnsense:major";
    private static readonly TimeSpan Look = TimeSpan.FromSeconds(10), Search = TimeSpan.FromMinutes(12), Longest = TimeSpan.FromHours(2), Restart = TimeSpan.FromMinutes(20), Settle = TimeSpan.FromSeconds(75), Busy = TimeSpan.FromMinutes(6);

    public async Task<(FirewallRunEntity? Run, string? Problem)> CreateAsync(BastionDbContext db, string kind, string title, IReadOnlyList<AgentEntity> agents, RunPlan options, IReadOnlyDictionary<string, string>? values, int first, DateTimeOffset? start, string user, CancellationToken ct)
    {
        if (agents.Count == 0) return (null, "Bitte mindestens eine Firewall wählen.");
        if (agents.Count > Most) return (null, $"Höchstens {Most} Firewalls auf einmal.");
        if (kind == Template && Items(options.Script) is not { Count: > 0 }) return (null, "Die Vorlage enthält keine Einträge.");
        if (kind == Template && Placeholders.Missing(options.Script!, KnownHolders, values) is { } missing) return (null, $"Für „{missing}“ fehlt der Wert.");
        return (await AddAsync(db, kind, title, [.. agents.Select(a => (a.Id, a.Hostname))], options, values, first, start, user, ct), null);
    }

    protected override Task<(bool Ok, string? Message, string? To, string? Output)> DoAsync(FirewallRunEntity run, RunItem item, RunPlan plan, CancellationToken ct)
        => run.Kind == Update ? UpdateAsync(run.Id, item.Id, plan.Major, run.CreatedBy ?? "Bastion", ct) : ApplyAsync(item.Id, plan, run.Title, run.CreatedBy ?? "Bastion", ct);

    /// <summary>Die Verbindung zum Agent läuft durch die Firewall selbst. Ist er da, geht auch das Netz.</summary>
    protected override Task<Guid?> GoneAsync(BastionDbContext db, IReadOnlyList<Guid> ids, CancellationToken ct) => Task.FromResult(ids.Select(i => (Guid?)i).FirstOrDefault(i => !tracker.IsConnected(i!.Value)));

    // ---- Vorlagen ----
    public static readonly IReadOnlyList<string> KnownHolders = ["name", "kunde", "standort", "version", "lan-adresse", "lan-netz"];
    public static IReadOnlyList<string> Asked(string itemsJson) => Placeholders.Asked(itemsJson, KnownHolders);

    public static List<OpnItem>? Items(string? json)
    {
        try { return JsonSerializer.Deserialize<List<OpnItem>>(json ?? "", OpnState.Json) is { } items && items.All(i => i is { Area: not null, Values: not null }) ? items : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>Setzt die Werte ein. Erst nach dem Zerlegen, damit Anführungszeichen darin nichts anrichten.</summary>
    public static List<OpnItem> Fill(IReadOnlyList<OpnItem> items, Func<string, string?> value) => [.. items.Select(i => i with { Values = i.Values.ToDictionary(v => v.Key, v => Placeholders.Fill(v.Value, value)) })];

    private static async Task<Func<string, string?>> ValuesAsync(BastionDbContext db, AgentEntity agent, IReadOnlyDictionary<string, string>? own, CancellationToken ct)
    {
        var lan = AreaRows.Read(await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agent.Id && s.Kind == "opn.interfaces").Select(s => s.DataJson).FirstOrDefaultAsync(ct))
            .FirstOrDefault(r => r.GetValueOrDefault("key") as string == "lan")?.GetValueOrDefault("ipv4") is string text ? text.Split('\n')[0] : "";
        var version = await VersionAsync(db, agent, ct);
        return n => n.ToLowerInvariant() switch
        {
            "name" => agent.Hostname, "kunde" => agent.Site?.Customer?.Name, "standort" => agent.Site?.Name, "version" => version,
            "lan-adresse" => lan.Split('/')[0], "lan-netz" => NetOf(lan), _ => Placeholders.Get(own, n),
        };
    }

    /// <summary>Version der OPNsense. Unter OsVersion steht das FreeBSD darunter.</summary>
    private static async Task<string?> VersionAsync(BastionDbContext db, AgentEntity agent, CancellationToken ct)
        => await db.Firewalls.AsNoTracking().Where(f => f.AgentId == agent.Id).Select(f => f.Version).FirstOrDefaultAsync(ct) ?? agent.OsVersion;

    /// <summary>„192.0.2.17/24“ → „192.0.2.0/24“.</summary>
    internal static string NetOf(string address)
    {
        if (address.Split('/') is not [var text, var length] || !System.Net.IPAddress.TryParse(text, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || !int.TryParse(length, out var bits) || bits is < 0 or > 32) return "";
        var b = ip.GetAddressBytes();
        var n = (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]) & (bits == 0 ? 0 : uint.MaxValue << (32 - bits));
        return $"{n >> 24}.{n >> 16 & 255}.{n >> 8 & 255}.{n & 255}/{bits}";
    }

    private static Task<AgentEntity?> FindAsync(BastionDbContext db, Guid id, CancellationToken ct) => db.Agents.Include(a => a.Site!.Customer).FirstOrDefaultAsync(a => a.Id == id, ct);

    private async Task<(bool, string?, string?, string?)> ApplyAsync(Guid id, RunPlan plan, string title, string user, CancellationToken ct)
    {
        await using var scope = Scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        if (await FindAsync(db, id, ct) is not { } agent) return (false, "Das Gerät gibt es nicht mehr.", null, null);
        var items = Fill(Items(plan.Script)!, await ValuesAsync(db, agent, Open(plan.Sealed), ct));
        ChangeResult r;
        // Ändert gerade jemand anderes etwas, wartet der Auftrag darauf, statt zu scheitern.
        for (var end = Time.GetUtcNow() + Busy; (r = await changes.RunAsync(db, agent, s => OpnPlans.ForItems(title, items, s), false, user, ct, toEnd: true)).Error is OpnChanges.Running or OpnChanges.Undecided && Time.GetUtcNow() < end;)
        {
            await Task.Delay(Look, Time, ct);
            db.ChangeTracker.Clear();
            agent = await FindAsync(db, id, ct) ?? agent;
        }
        await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(null, user, "opnsense.change", agent, r.What ?? title, CancellationToken.None, r.Error);
        return (r.State == ChangeResult.Done, r.Message, null, null);
    }

    // ---- Updates ----
    private async Task<(bool, string?, string?, string?)> UpdateAsync(Guid run, Guid id, bool major, string user, CancellationToken ct)
    {
        await using var scope = Scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        if (await FindAsync(db, id, ct) is not { } agent) return (false, "Das Gerät gibt es nicht mehr.", null, null);
        if (!tracker.IsConnected(id)) return (false, AgentActionService.Offline, null, null);
        var from = await VersionAsync(db, agent, ct);
        await SaveAsync(run, p => Set(p, id, i => i with { From = from }), ct);
        var (before, searching) = await SearchAsync(id, user, ct);
        if (before is null) return (false, searching, null, null);
        var wanted = Wanted(before, major);
        if (wanted.Count == 0) return (true, major ? "Es gibt keine neue Hauptversion." : "War schon aktuell.", from, null);
        // Vor der Hauptversion gehören die Updates der jetzigen, so verlangt es die OPNsense.
        if (major && Wanted(before, false).Count > 0) return (false, "Diese Firewall braucht vor der neuen Hauptversion erst ihre Updates.", null, null);
        if (!agent.ConfigBackupOff && await backups.TakeAsync(db, id, null, ct) is { Row: null } none) return (false, $"Nicht aktualisiert, denn die Sicherung vorher ging nicht: {none.Result.Message}", null, null);

        var started = await actions.RunAsync(id, AgentActions.UpdateAction, new Dictionary<string, string> { ["op"] = "install", ["ids"] = string.Join(',', wanted) }, user, ct);
        await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(null, user, "updates.install", agent, major ? "Neue Hauptversion" : $"{wanted.Count} Updates, in einem Auftrag für mehrere Firewalls", CancellationToken.None, started.Failure());
        if (!started.Ok || started.JobId() is not { } job) return (false, started.Message, null, null);
        var (problem, output) = await FollowAsync(id, job, user, ct);
        // Danach startet die Firewall oft von selbst neu. Ob es gewirkt hat, sagt nur eine neue Suche.
        await Task.Delay(Settle, Time, ct);
        for (var end = Time.GetUtcNow() + Restart + (major ? Restart : TimeSpan.Zero); ;)
        {
            if (tracker.IsConnected(id) && (await SearchAsync(id, user, ct)).State is { } now && (Wanted(now, major) is { Count: 0 } || Time.GetUtcNow() > end))
            {
                var left = Wanted(now, major).Count;
                if (left > 0) return (false, problem ?? (major ? "Die neue Hauptversion ist danach noch nicht installiert." : $"Danach fehlen noch {left} Updates."), null, output);
                await reader.ReadAsync(db, id, null, "Bastion", ct);
                db.ChangeTracker.Clear();
                var version = await db.Firewalls.AsNoTracking().Where(f => f.AgentId == id).Select(f => f.Version).FirstOrDefaultAsync(ct);
                return (true, null, version, null);
            }
            if (Time.GetUtcNow() > end) return (false, problem ?? "Danach nicht mehr erreichbar", null, output);
            // Ist etwas schiefgegangen, startet auch nichts neu.
            if (problem is not null && tracker.IsConnected(id)) return (false, problem, null, output);
            await Task.Delay(Look, Time, ct);
        }
    }

    private static List<string> Wanted(UpdateStateDto state, bool major) => [.. state.Available.Select(u => u.Id).Where(i => i == Major == major)];

    private async Task<UpdateStateDto?> StateAsync(Guid id, string user, CancellationToken ct)
    {
        var r = await actions.RunAsync(id, AgentActions.Updates, new Dictionary<string, string>(), user, ct);
        try { return r.Ok ? JsonSerializer.Deserialize<UpdateStateDto>(r.Output ?? "", JsonSerializerOptions.Web) : null; }
        catch (JsonException) { return null; }
    }

    private async Task<(UpdateStateDto? State, string? Problem)> SearchAsync(Guid id, string user, CancellationToken ct)
    {
        var last = (await StateAsync(id, user, ct))?.ScannedUtc;
        var asked = await actions.RunAsync(id, AgentActions.UpdateAction, new Dictionary<string, string> { ["op"] = "scan" }, user, ct);
        for (var end = Time.GetUtcNow() + Search; Time.GetUtcNow() < end && tracker.IsConnected(id);)
        {
            await Task.Delay(Look, Time, ct);
            if (await StateAsync(id, user, ct) is not { Job: null } state) continue;
            if (state.ScannedUtc is { } at && at > (last ?? DateTimeOffset.MinValue)) return state.LastError is { Length: > 0 } error ? (null, error) : (state, null);
            if (state.LastError is { Length: > 0 } problem) return (null, problem);
            // Die Suche lief nicht an oder ein Neustart kam dazwischen.
            if (!asked.Ok) return (null, asked.Message);
        }
        return (null, "Die Suche nach Updates wurde nicht fertig.");
    }

    /// <summary>Wartet, bis der Auftrag zu Ende ist oder die Firewall neu startet.</summary>
    private async Task<(string? Problem, string? Output)> FollowAsync(Guid id, string job, string user, CancellationToken ct)
    {
        string? output = null;
        for (var end = Time.GetUtcNow() + Longest; Time.GetUtcNow() < end;)
        {
            await Task.Delay(Look, Time, ct);
            if (!tracker.IsConnected(id)) return (null, output);
            if ((await StateAsync(id, user, ct))?.Installs?.FirstOrDefault(i => i.Id == job) is not { } mine) continue;
            output = mine.Output is { Length: > 3000 } long_ ? "…" + long_[^3000..] : mine.Output;
            if (mine.Status == "ok") return (null, output);
            // Nach einem Neustart gilt der Auftrag als unterbrochen, auch wenn alles geklappt hat.
            if (mine.Status == "failed") return (mine.ExitCode is null && mine.Message?.Contains("neu gestartet") == true ? null : mine.Message ?? "Das Update ist fehlgeschlagen.", output);
        }
        return ("Das Update ist nach zwei Stunden nicht fertig geworden.", output);
    }
}
