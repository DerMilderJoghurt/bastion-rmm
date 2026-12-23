using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Extensions;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Updates;

/// <summary>Eine Paketquelle für Chocolatey, eine Zeile in den Einstellungen.</summary>
/// <param name="Address">null bei einer Quelle aus einer Erweiterung, die Adresse steht in deren signierter Datei.</param>
/// <param name="Password">Verschlüsselt.</param>
/// <param name="Rules">Zuweisungen, für deren Geräte sie gilt. null = alle Geräte.</param>
public sealed record PackageRepository(string Id, string Name, string? Address, string? User, string? Password, string? Extension, bool Enabled, int Order, IReadOnlyList<Guid>? Rules = null)
{
    [JsonIgnore] public bool HasPassword => Password is not null;
}

/// <summary>
/// Paketquellen für Chocolatey (ab 0.68.6). Ohne Quelle ist Chocolatey aus. Das öffentliche Verzeichnis lässt sich nicht eintragen, siehe
/// <see cref="PackageAddress"/>. Jedes Gerät bekommt nur die Quellen, die für es gelten, in der eingestellten Reihenfolge.
/// </summary>
public sealed class PackageRepositories
{
    public const string Choco = "choco";
    public const int Max = 10;
    private const string KeyPrefix = "packages.choco.";
    private const string Icon = "M12 3l8 4.5v9L12 21l-8-4.5v-9zM12 12l8-4.5M12 12v9M12 12L4 7.5";
    private static readonly SourceInfo Info = new(Choco, "Chocolatey", Icon, ["-y", "--no-progress"], "Chocolatey kommt aus der ersten Paketquelle, die es hat.");

    private readonly ExtensionCatalog _extensions;
    private readonly AgentConnectionTracker _tracker;
    private readonly IHubContext<AgentHub, IAgentHubClient> _hub;
    private readonly ILogger<PackageRepositories> _logger;
    private readonly IDataProtector _protector;
    private readonly SemaphoreSlim _gate = new(1, 1);
    /// <summary>Was jedes Gerät zuletzt bekommen hat, als Prüfsumme.</summary>
    private readonly ConcurrentDictionary<Guid, string> _sent = new();
    private volatile IReadOnlyList<PackageRepository> _stored = [];

    public PackageRepositories(ExtensionCatalog extensions, AgentConnectionTracker tracker, IHubContext<AgentHub, IAgentHubClient> hub, IDataProtectionProvider dataProtection, ILogger<PackageRepositories> logger)
    {
        (_extensions, _tracker, _hub, _logger) = (extensions, tracker, hub, logger);
        _protector = dataProtection.CreateProtector("Bastion.PackageRepository.Password.v1");
        extensions.Changed = ChangedAsync;
    }

    /// <summary>In der eingestellten Reihenfolge. Quellen aus Erweiterungen stehen dabei, solange die Erweiterung eingeschaltet ist, neue am Ende.</summary>
    public IReadOnlyList<PackageRepository> All => Merge(_stored, _extensions.All.Where(e => e.Active && e.Package!.Manifest.Kind == ExtensionPackage.RepositoryKind).Select(e => e.Package!.Manifest));

    internal static IReadOnlyList<PackageRepository> Merge(IReadOnlyList<PackageRepository> stored, IEnumerable<ExtensionManifest> extensions)
    {
        var active = extensions.Where(m => m.Repository!.Manager == Choco).ToDictionary(m => m.Id);
        var known = stored.Where(r => r.Extension is null || active.ContainsKey(r.Extension)).Select(r => r.Extension is { } id ? r with { Name = active[id].Repository!.Name } : r).ToList();
        return [.. known.Concat(active.Values.Where(m => known.All(r => r.Extension != m.Id)).Select(m => new PackageRepository("x" + m.Id, m.Repository!.Name, null, null, null, m.Id, true, int.MaxValue))).OrderBy(r => r.Order).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public PackageRepository? Find(string? id) => All.FirstOrDefault(r => r.Id == id);
    public bool Enabled => All.Any(r => r.Enabled);
    /// <summary>Adresse zum Anzeigen.</summary>
    public string AddressOf(PackageRepository r) => r.Address ?? _extensions.All.FirstOrDefault(e => e.State.Id == r.Extension)?.Package?.Manifest.Repository?.Address ?? "";

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var rows = await db.Settings.AsNoTracking().Where(s => s.Key.StartsWith(KeyPrefix)).ToListAsync(ct);
        var list = new List<PackageRepository>();
        foreach (var row in rows)
            try { if (JsonSerializer.Deserialize<PackageRepository>(row.Value) is { } r) list.Add(r); }
            catch (JsonException) { _logger.LogWarning("Eine gespeicherte Paketquelle ist nicht lesbar"); }
        _stored = list;
        _extensions.BuiltIn = Enabled ? Info : null;
        await _extensions.CleanAsync(db, ct);
    }

    public static string NewId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
    public string Protect(string password) => _protector.Protect(password);

    /// <summary>Speichert eine Quelle, neue am Ende der Liste.</summary>
    /// <exception cref="ExtensionException">Mit einem Text für die Oberfläche.</exception>
    public async Task SaveAsync(BastionDbContext db, PackageRepository repository, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var all = All;
            if (all.All(r => r.Id != repository.Id))
            {
                if (all.Count(r => r.Extension is null) >= Max) throw new ExtensionException($"Es sind schon {Max} Paketquellen eingetragen. Bitte zuerst eine entfernen.");
                // Vor den Quellen aus Erweiterungen: Die eigene soll zuerst gefragt werden.
                List<PackageRepository> list = [.. all];
                var at = list.FindIndex(r => r.Extension is not null);
                list.Insert(at < 0 ? list.Count : at, repository);
                await StoreAsync(db, list, ct);
            }
            else await StoreAsync(db, all.Select(r => r.Id == repository.Id ? repository : r).ToList(), ct);
        }
        finally { _gate.Release(); }
        await ChangedAsync(db, ct);
    }

    public async Task MoveAsync(BastionDbContext db, string id, int by, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            List<PackageRepository> list = [.. All];
            var at = list.FindIndex(r => r.Id == id);
            if (at < 0 || at + by < 0 || at + by >= list.Count) return;
            (list[at], list[at + by]) = (list[at + by], list[at]);
            await StoreAsync(db, list, ct);
        }
        finally { _gate.Release(); }
        await ChangedAsync(db, ct);
    }

    public async Task<PackageRepository?> RemoveAsync(BastionDbContext db, string id, CancellationToken ct)
    {
        PackageRepository? removed;
        await _gate.WaitAsync(ct);
        try
        {
            removed = _stored.FirstOrDefault(r => r.Id == id && r.Extension is null);
            if (removed is null) return null;
            await db.Settings.Where(s => s.Key == KeyPrefix + id).ExecuteDeleteAsync(ct);
            _stored = _stored.Where(r => r.Id != id).ToList();
        }
        finally { _gate.Release(); }
        await ChangedAsync(db, ct);
        return removed;
    }

    private async Task StoreAsync(BastionDbContext db, List<PackageRepository> list, CancellationToken ct)
    {
        var rows = await db.Settings.Where(s => s.Key.StartsWith(KeyPrefix)).ToDictionaryAsync(s => s.Key, ct);
        var ordered = list.Select((r, n) => r with { Order = n }).ToList();
        foreach (var r in ordered)
        {
            if (!rows.TryGetValue(KeyPrefix + r.Id, out var row)) db.Settings.Add(row = new SettingEntity { Key = KeyPrefix + r.Id });
            row.Value = JsonSerializer.Serialize(r);
        }
        await db.SaveChangesAsync(ct);
        // Was zu einer gerade ausgeschalteten Erweiterung gehört, bleibt gespeichert und gilt wieder, sobald sie an ist.
        _stored = [.. ordered, .. _stored.Where(o => ordered.All(r => r.Id != o.Id))];
    }

    private async Task ChangedAsync(BastionDbContext db, CancellationToken ct)
    {
        _extensions.BuiltIn = Enabled ? Info : null;
        await _extensions.CleanAsync(db, ct);
        await RefreshAsync(db, ct);
    }

    // ---------- Was für welches Gerät gilt ----------

    public static bool Supports(string? platform, string? version) => platform == "windows" && AgentFeatures.Supports(version, AgentFeatures.PackageRepositoriesMinVersion);

    /// <summary>Paketquellen für ein Gerät; null, wenn sein Agent sie nicht kennt.</summary>
    public async Task<PackageSetupDto?> ForAsync(BastionDbContext db, Guid agent, CancellationToken ct)
        => (await ForAsync(db, db.Agents.Where(a => a.Id == agent), ct)).TryGetValue(agent, out var setup) ? setup : null;

    public async Task<Dictionary<Guid, PackageSetupDto>> ForAsync(BastionDbContext db, IQueryable<AgentEntity> agents, CancellationToken ct)
    {
        var devices = (await agents.AsNoTracking().Where(a => a.OsPlatform == "windows" && a.RemovalRequestedUtc == null).Select(a => new { a.Id, a.AgentVersion }).ToListAsync(ct))
            .Where(a => Supports("windows", a.AgentVersion)).Select(a => a.Id).ToList();
        var enabled = All.Where(r => r.Enabled).ToList();
        var hits = await MatchesAsync(db, agents, enabled.SelectMany(r => r.Rules ?? []).ToHashSet(), ct);
        var dtos = enabled.Select(r => (r.Rules, Dto: Describe(r))).ToList();
        return devices.ToDictionary(id => id, id => new PackageSetupDto(dtos.Where(r => r.Dto is not null && (r.Rules is null || r.Rules.Any(rule => hits.Contains((id, rule))))).Select(r => r.Dto!).ToList()));
    }

    private static async Task<HashSet<(Guid Device, Guid Rule)>> MatchesAsync(BastionDbContext db, IQueryable<AgentEntity> agents, HashSet<Guid> rules, CancellationToken ct)
    {
        if (rules.Count == 0) return [];
        var entities = await db.AssignmentRules.AsNoTracking().ToListAsync(ct);
        var definitions = entities.ToDictionary(r => r.Id, RuleDefinition.From);
        var facts = await AssignmentLoader.DevicesAsync(db, agents, AssignmentLoader.UsedFields(definitions.Values), ct);
        var evaluator = new AssignmentEvaluator(definitions, await AssignmentLoader.CustomTypesAsync(db, ct));
        return [.. from rule in entities where rule.Active && rules.Contains(rule.Id) from device in facts where evaluator.Matches(definitions[rule.Id], device) select (device.Id, rule.Id)];
    }

    /// <summary>Wie der Agent die Quelle bekommt, mit Kennwort im Klartext. null, wenn es sich nicht mehr entschlüsseln lässt.</summary>
    public PackageRepositoryDto? Describe(PackageRepository r)
    {
        if (r.Extension is not null) return new PackageRepositoryDto(r.Id, r.Name, null, Extension: r.Extension);
        try { return new PackageRepositoryDto(r.Id, r.Name, r.Address, r.User, r.Password is null ? null : _protector.Unprotect(r.Password)); }
        catch (CryptographicException)
        {
            _logger.LogWarning("Das Kennwort der Paketquelle {Name} ist nicht mehr lesbar, bitte neu eintragen", r.Name);
            return null;
        }
    }

    /// <summary>Schickt verbundenen Geräten ihre Quellen, wenn sich daran etwas geändert hat. Alle anderen bekommen sie beim nächsten Verbinden.</summary>
    public async Task RefreshAsync(BastionDbContext db, CancellationToken ct)
    {
        foreach (var (id, setup) in await ForAsync(db, db.Agents, ct))
        {
            if (!_tracker.IsConnected(id) || _sent.TryGetValue(id, out var last) && last == Fingerprint(setup)) continue;
            try { await SendAsync(_hub.Clients.Group(AgentHub.GroupFor(id)), id, setup); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogWarning("Paketquellen nicht an {AgentId} geschickt: {Message}", id, ex.Message); }
        }
    }

    public async Task SendAsync(IAgentHubClient client, Guid id, PackageSetupDto setup)
    {
        await client.ConfigurePackages(setup);
        _sent[id] = Fingerprint(setup);
    }

    private static string Fingerprint(PackageSetupDto setup) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(setup))));
}

/// <summary>Zuweisungen können sich ändern, ohne dass jemand die Paketquellen anfasst.</summary>
public sealed class PackageRepositoryService(IServiceScopeFactory scopes, PackageRepositories repositories, TimeProvider time, ILogger<PackageRepositoryService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10), time);
        while (await timer.WaitForNextTickAsync(ct))
        {
            if (repositories.All.All(r => r.Rules is null)) continue;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await repositories.RefreshAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Paketquellen nicht ausgewertet"); }
        }
    }
}
