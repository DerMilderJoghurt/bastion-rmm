using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Sensors;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Sensors;

/// <summary>Eine Fassung eines Sensors.</summary>
/// <param name="Stored">Zeile in der Datenbank, null = aus dem Image.</param>
public sealed record SensorVersion(SensorPackage Package, SensorPackageEntity? Stored)
{
    public string Version => Package.Manifest.Version;
    public string Source => Stored?.Source ?? SensorPackageEntity.FromImage;
    /// <summary>Etwa „Ping 1.1.0“.</summary>
    public string Label => $"{Package.Manifest.Name} {Version}";
    public bool Released => Stored is null || Stored.ReleasedUtc is not null;
    /// <summary>Braucht dieser Sensor eine neuere Version von Bastion?</summary>
    public bool Fits => UpdateSignature.CompareVersions(SensorCatalog.Server, Package.Manifest.MinServer) >= 0;
}

/// <summary>
/// Sensoren, aus denen die Checks bestehen (ab 0.76.0). Die mitgelieferten gelten sofort. Neuere von GitHub oder aus einer hochgeladenen Datei bekommen die
/// Geräte erst nach der Freigabe, ohne Update von Bastion selbst.
/// </summary>
public sealed class SensorCatalog(UpdateSigningKey signing, LanguageStore languages, SensorStarts starts, SensorSchedule schedule, ILogger<SensorCatalog> logger)
{
    /// <summary>So viele geholte Fassungen je Sensor bleiben gespeichert.</summary>
    public const int Keep = 5;
    internal static string Server { get; } = AppInfo.Version.Split('-', '+')[0];

    private static readonly IReadOnlyList<SensorVersion> Image = [.. typeof(SensorCatalog).Assembly.GetManifestResourceNames().Where(n => n.StartsWith("sensor/", StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal))
        .Select(n => new SensorVersion(SensorPackage.Open(SensorPackage.Pack(Resource(n), Resource(n[..^5] + ".dll", required: false) is { Length: > 0 } own ? own : Shared(Resource(n)))), null))];

    /// <summary>Mehrere kleine Sensoren teilen sich eine Datei. Sie heißt wie der Namensraum ihrer Klasse.</summary>
    private static byte[] Shared(byte[] json)
    {
        using var manifest = JsonDocument.Parse(json);
        return manifest.RootElement.GetProperty("entry").GetString() is { } entry && entry.LastIndexOf('.') is > 0 and var dot ? Resource($"sensors/{entry[..dot]}.dll", required: false) : [];
    }

    private static readonly SensorPlans ImagePlans = SensorPlans.Open(Resource("sensor-plans"));

    /// <summary>Einstellung mit den Programmen zu mitgelieferten Fassungen.</summary>
    private const string ProgramsKey = "sensors.programs";

    private readonly ConcurrentDictionary<string, string> _signatures = new();
    private volatile IReadOnlyDictionary<string, IReadOnlyDictionary<string, SensorProgramDto>> _programs = new Dictionary<string, IReadOnlyDictionary<string, SensorProgramDto>>();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile IReadOnlyList<SensorVersion> _all = Image;
    private volatile SensorPlans _plans = ImagePlans;

    public SensorStarts Starts => starts;
    public SensorSchedule Schedule => schedule;
    /// <summary>Alle Fassungen, die neueste zuerst.</summary>
    public IReadOnlyList<SensorVersion> All => _all;
    /// <summary>Was noch kommt. Was es schon gibt, steht hier nicht mehr.</summary>
    public IReadOnlyList<SensorPlan> Plans => [.. _plans.Plans.Where(p => Find(p.Id) is null)];
    public string PlansVersion => _plans.Version;
    public bool PlansFetched => _plans != ImagePlans;
    /// <summary>Wird gerufen, wenn die Geräte einen anderen Stand bekommen.</summary>
    public Func<BastionDbContext, CancellationToken, Task>? Changed { get; set; }

    /// <summary>Was die Geräte bekommen: je Sensor die höchste freigegebene Fassung, die zu diesem Bastion passt.</summary>
    public IReadOnlyList<SensorVersion> Active => [.. _all.Where(v => v.Released && v.Fits).GroupBy(v => v.Package.Manifest.Id).Select(g => g.First()).OrderBy(v => v.Package.Manifest.Name, StringComparer.CurrentCultureIgnoreCase)];
    public SensorVersion? ActiveOf(string? id) => _all.FirstOrDefault(v => v.Package.Manifest.Id == id && v.Released && v.Fits);
    /// <summary>
    /// Was ein Gerät bekommt. Testgeräte haben eine neuere Fassung schon vor der Freigabe, alle anderen, sobald sie laut Reihenfolge dran sind. Mitgelieferte warten nie, und ein Sensor,
    /// den das Gerät sonst gar nicht hätte, auch nicht.
    /// </summary>
    public SensorVersion? ActiveOf(string id, Guid agent)
    {
        var mine = _all.Where(v => v.Package.Manifest.Id == id && v.Fits);
        return mine.FirstOrDefault(v => v.Stored?.TestDevices.Contains(agent) == true || v.Released && (WaitFor(v, agent) is null || schedule.Runs(agent, id, v.Version))) ?? mine.LastOrDefault(v => v.Released);
    }

    private AgentWait? WaitFor(SensorVersion v, Guid agent) => v.Stored is null ? null : schedule.WaitFor(agent, SensorSchedule.Key(v.Package.Manifest.Id, v.Version), v.Stored.ReleasedUtc);

    /// <summary>Neuere freigegebene Fassung, auf die das Gerät laut Reihenfolge noch wartet.</summary>
    public (SensorVersion Version, AgentWait Wait)? PlannedFor(string id, Guid agent)
    {
        if (!schedule.IsActive || ActiveOf(id, agent) is not { } now) return null;
        foreach (var v in _all.Where(v => v.Package.Manifest.Id == id && v.Fits && v.Released && UpdateSignature.CompareVersions(v.Version, now.Version) > 0))
            if (WaitFor(v, agent) is { } wait) return (v, wait);
        return null;
    }
    public SensorManifest? Find(string? id) => ActiveOf(id)?.Package.Manifest;

    /// <summary>Inhalt für den Agent, nur von der Fassung, die für ihn gerade gilt.</summary>
    public byte[]? ZipOf(string id, string version, Guid agent) => ActiveOf(id, agent) is { } v && v.Version == version ? v.Package.Zip : null;

    public SensorOfferDto? Offer(string id, Guid agent)
    {
        if (ActiveOf(id, agent) is not { Package.Manifest.Server: false } active) return null;
        var (m, sha) = (active.Package.Manifest, active.Package.Sha256);
        SensorOfferDto offer = new(m.Id, m.Version, sha, m.MinAgent, _signatures.GetOrAdd($"{m.Id}/{m.Version}/{sha}", _ => signing.SignSensor(m.Id, m.Version, sha)));
        return ProgramsOf(active) is not { Count: > 0 } programs ? offer
            : offer with { Programs = programs, ProgramsSignature = _signatures.GetOrAdd($"{m.Id}/{m.Version}/{string.Join(' ', programs.Values.Select(p => p.File))}", _ => signing.SignSensorPrograms(m.Id, m.Version, programs)) };
    }

    /// <summary>Das Programm für ein System, nur von der Fassung, die für das Gerät gerade gilt.</summary>
    public SensorProgramDto? ProgramOf(string id, string version, string platform, Guid agent) => ActiveOf(id, agent) is { } v && v.Version == version ? ProgramsOf(v).GetValueOrDefault(platform) : null;

    /// <summary>Im Image stecken keine Programme, sonst wäre es viel größer. Ihre Prüfsummen kommen dann aus derselben Fassung im Release.</summary>
    private IReadOnlyDictionary<string, SensorProgramDto> ProgramsOf(SensorVersion v)
        => v.Package.Programs.Count > 0 ? v.Package.Programs : _programs.GetValueOrDefault(SensorSchedule.Key(v.Package.Manifest.Id, v.Version)) ?? SensorPackage.NoPrograms;

    /// <summary>Mitgelieferte Fassungen, zu denen Bastion noch keine Programme kennt.</summary>
    public IReadOnlyList<SensorVersion> WithoutPrograms => [.. _all.Where(v => v is { Stored: null, Package.Manifest.Server: false } && ProgramsOf(v).Count == 0)];

    /// <summary>Merkt sich die Programme zu einer mitgelieferten Fassung. Der Sensor selbst bleibt der aus dem Image.</summary>
    /// <returns>Ob welche dabei waren.</returns>
    /// <exception cref="SensorException">Mit einem Text für die Oberfläche.</exception>
    public async Task<bool> AddProgramsAsync(BastionDbContext db, byte[] file, string publicKey, CancellationToken ct)
    {
        var package = SensorPackage.OpenSigned(file, publicKey);
        if (package.Programs.Count == 0 || WithoutPrograms.All(v => (v.Package.Manifest.Id, v.Version) != (package.Manifest.Id, package.Manifest.Version))) return false;
        await _gate.WaitAsync(ct);
        try
        {
            var mine = Image.Select(v => SensorSchedule.Key(v.Package.Manifest.Id, v.Version)).ToHashSet();
            var saved = await SavedProgramsAsync(db, ct);
            saved[SensorSchedule.Key(package.Manifest.Id, package.Manifest.Version)] = package.Programs;
            var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == ProgramsKey, ct);
            if (row is null) db.Settings.Add(row = new() { Key = ProgramsKey });
            row.Value = JsonSerializer.Serialize(saved.Where(p => mine.Contains(p.Key)).ToDictionary());
            await db.SaveChangesAsync(ct);
            await LoadAsync(db, publicKey, ct);
        }
        finally { _gate.Release(); }
        if (Changed is { } changed) await changed(db, ct);
        return true;
    }

    private static async Task<Dictionary<string, IReadOnlyDictionary<string, SensorProgramDto>>> SavedProgramsAsync(BastionDbContext db, CancellationToken ct)
        => await db.Settings.AsNoTracking().Where(s => s.Key == ProgramsKey).Select(s => s.Value).FirstOrDefaultAsync(ct) is { Length: > 0 } json
            ? JsonSerializer.Deserialize<Dictionary<string, IReadOnlyDictionary<string, SensorProgramDto>>>(json) ?? [] : [];

    /// <param name="publicKey">Schlüssel des Herausgebers aus den Einstellungen.</param>
    public async Task LoadAsync(BastionDbContext db, string publicKey, CancellationToken ct = default)
    {
        List<SensorVersion> stored = [];
        foreach (var row in await db.SensorPackages.AsNoTracking().ToListAsync(ct))
            try { stored.Add(new(SensorPackage.OpenSigned(row.Data, publicKey), row)); }
            catch (SensorException ex) { logger.LogWarning("Sensor {Sensor} {Version} nicht verwendet: {Message}", row.Sensor, row.Version, ex.Message); }
        var plans = ImagePlans;
        if (await db.Settings.AsNoTracking().Where(s => s.Key == SensorPlans.SettingKey).Select(s => s.Value).FirstOrDefaultAsync(ct) is { Length: > 0 } saved)
            try { if (SensorPlans.OpenSigned(Convert.FromBase64String(saved), publicKey) is var own && own.IsNewerThan(plans)) plans = own; }
            catch (Exception ex) when (ex is SensorException or FormatException) { logger.LogWarning("Gespeicherte Vorschau-Liste nicht verwendet: {Message}", ex.Message); }
        // War eine Fassung schon geholt, bevor sie mit einem Update von Bastion ins Image kam, sind ihre Programme bekannt.
        var programs = await SavedProgramsAsync(db, ct);
        foreach (var v in stored.Where(v => v.Package.Programs.Count > 0)) programs[SensorSchedule.Key(v.Package.Manifest.Id, v.Version)] = v.Package.Programs;
        _programs = programs;
        Use(stored, plans);
    }

    /// <summary>Nimmt eine neuere Vorschau-Liste auf. Sie gilt sofort, eine Freigabe braucht sie nicht: Auf den Geräten ändert sich nichts.</summary>
    /// <exception cref="SensorException">Mit einem Text für die Oberfläche.</exception>
    public async Task<SensorPlans?> AddPlansAsync(BastionDbContext db, byte[] file, string publicKey, CancellationToken ct)
    {
        var plans = SensorPlans.OpenSigned(file, publicKey);
        await _gate.WaitAsync(ct);
        try
        {
            if (!plans.IsNewerThan(_plans)) return null;
            var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == SensorPlans.SettingKey, ct);
            if (row is null) db.Settings.Add(row = new() { Key = SensorPlans.SettingKey });
            row.Value = Convert.ToBase64String(file);
            await db.SaveChangesAsync(ct);
            await LoadAsync(db, publicKey, ct);
        }
        finally { _gate.Release(); }
        return plans;
    }

    private void Use(IEnumerable<SensorVersion> stored, SensorPlans plans)
    {
        _plans = plans;
        // Gibt es dieselbe Version doppelt, gilt die aus dem Image.
        _all = [.. Image.Concat(stored).DistinctBy(v => (v.Package.Manifest.Id, v.Version)).OrderByDescending(v => v.Version, Comparer<string>.Create(UpdateSignature.CompareVersions))];
        languages.UseSensors(_all.Where(v => v.Fits).Select(v => v.Package.Manifest.Texts).Append(plans.Texts).OfType<IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>>());
    }

    /// <summary>Nimmt eine geprüfte Datei auf. Freigegeben ist sie damit noch nicht.</summary>
    /// <exception cref="SensorException">Mit einem Text für die Oberfläche.</exception>
    public async Task<SensorPackage> AddAsync(BastionDbContext db, byte[] file, string publicKey, string source, string? by, CancellationToken ct)
    {
        var package = SensorPackage.OpenSigned(file, publicKey);
        var m = package.Manifest;
        if (m.Server && package.Assembly.Length == 0) throw new SensorException("Diesen Sensor bringt nur ein Update von Bastion selbst mit.");
        await _gate.WaitAsync(ct);
        try
        {
            if (_all.Any(v => v.Package.Manifest.Id == m.Id && v.Version == m.Version)) throw new SensorException($"„{m.Name}“ {m.Version} ist schon da.");
            db.SensorPackages.Add(new() { Id = Guid.CreateVersion7(), Sensor = m.Id, Version = m.Version, Source = source, Data = file, Sha256 = package.Sha256, AddedUtc = DateTimeOffset.UtcNow, AddedBy = by });
            await db.SaveChangesAsync(ct);
            // Die gerade gültige und die danach folgenden bleiben, damit ein Zurückziehen etwas zum Zurückgehen hat.
            var active = ActiveOf(m.Id);
            var old = (await db.SensorPackages.AsNoTracking().Where(p => p.Sensor == m.Id).Select(p => new { p.Id, p.Version }).ToListAsync(ct))
                .OrderByDescending(p => p.Version, Comparer<string>.Create(UpdateSignature.CompareVersions)).Skip(Keep).Where(p => p.Id != active?.Stored?.Id).Select(p => p.Id).ToList();
            if (old.Count > 0) await db.SensorPackages.Where(p => old.Contains(p.Id)).ExecuteDeleteAsync(ct);
            await LoadAsync(db, publicKey, ct);
        }
        finally { _gate.Release(); }
        return package;
    }

    /// <summary>Gibt eine Fassung frei oder zieht sie zurück. Danach gilt wieder die höchste freigegebene.</summary>
    public Task<SensorVersion?> ReleaseAsync(BastionDbContext db, Guid id, bool release, string publicKey, string by, CancellationToken ct) => ChangeAsync(db, id, publicKey, v => !release || v.Fits, p =>
    {
        p.ReleasedUtc = release ? DateTimeOffset.UtcNow : null;
        p.ReleasedBy = release ? by : null;
        p.WithdrawnUtc = release ? null : DateTimeOffset.UtcNow;
        if (!release) p.TestDevices = [];
    }, ct);

    /// <summary>Diese Geräte bekommen die Fassung schon vor der Freigabe.</summary>
    public Task<SensorVersion?> TestAsync(BastionDbContext db, Guid id, IReadOnlyList<Guid> agents, string publicKey, CancellationToken ct)
        => ChangeAsync(db, id, publicKey, v => v is { Fits: true, Released: false, Package.Manifest.Server: false }, p =>
        {
            p.TestDevices = [.. agents];
            if (agents.Count > 0) p.WithdrawnUtc = null;
        }, ct);

    /// <summary>Wartende Geräte bekommen eine freigegebene Fassung sofort, ohne Rücksicht auf die Reihenfolge.</summary>
    public Task<SensorVersion?> NowAsync(BastionDbContext db, Guid id, IReadOnlyList<Guid> agents, string publicKey, CancellationToken ct)
        => ChangeAsync(db, id, publicKey, v => v is { Fits: true, Released: true }, p => p.TestDevices = [.. p.TestDevices.Union(agents)], ct);

    /// <summary>Löscht eine Fassung, die nicht freigegeben ist.</summary>
    public async Task<SensorVersion?> DeleteAsync(BastionDbContext db, Guid id, string publicKey, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        SensorVersion found;
        try
        {
            if (_all.FirstOrDefault(v => v.Stored?.Id == id) is not { Released: false } version) return null;
            found = version;
            await db.SensorPackages.Where(p => p.Id == id).ExecuteDeleteAsync(ct);
            await LoadAsync(db, publicKey, ct);
        }
        finally { _gate.Release(); }
        if (Changed is { } changed) await changed(db, ct);
        return found;
    }

    private async Task<SensorVersion?> ChangeAsync(BastionDbContext db, Guid id, string publicKey, Func<SensorVersion, bool> allowed, Action<SensorPackageEntity> change, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        SensorVersion version;
        try
        {
            if (_all.FirstOrDefault(v => v.Stored?.Id == id) is not { } found || !allowed(found) || await db.SensorPackages.FirstOrDefaultAsync(p => p.Id == id, ct) is not { } row) return null;
            version = found;
            change(row);
            await db.SaveChangesAsync(ct);
            await LoadAsync(db, publicKey, ct);
        }
        finally { _gate.Release(); }
        if (Changed is { } changed) await changed(db, ct);
        return version;
    }

    /// <param name="required">Ein Sensor, den Bastion mit eigenem Code auswertet, hat keine DLL.</param>
    private static byte[] Resource(string name, bool required = true)
    {
        using var stream = typeof(SensorCatalog).Assembly.GetManifestResourceStream(name);
        if (stream is null && !required) return [];
        ArgumentNullException.ThrowIfNull(stream, name);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
