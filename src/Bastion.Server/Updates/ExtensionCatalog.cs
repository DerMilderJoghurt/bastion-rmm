using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bastion.Extensions;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Tls;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Updates;

/// <summary>Was Bastion sich zu einer Erweiterung merkt. Die Datei selbst liegt im Datenverzeichnis.</summary>
/// <param name="AddedBy">Wer sie hochgeladen oder das Einspielen von GitHub angeklickt hat.</param>
/// <param name="Repository">GitHub-Repository, aus dem sie kam; null = von Hand hochgeladen.</param>
/// <param name="Notice">Prüfsumme der bestätigten Hinweise. Ändern sie sich mit einer neuen Fassung, zeigt die Seite das an.</param>
public sealed record ExtensionState(string Id, string Name, string Version, bool Enabled, DateTimeOffset AddedUtc, string? AddedBy, string? Repository = null,
    DateTimeOffset? ConfirmedUtc = null, string? ConfirmedBy = null, string? Notice = null);

/// <param name="Package">null, wenn sich die Datei nicht verwenden lässt.</param>
/// <param name="Problem">Warum sie gerade nicht läuft, als Text für die Oberfläche.</param>
public sealed record InstalledExtension(ExtensionState State, ExtensionPackage? Package, string? Problem)
{
    public bool Active => State.Enabled && Package is not null && Problem is null;
    /// <summary>Seit der Bestätigung haben sich die Hinweise geändert.</summary>
    public bool NoticeChanged => State is { Enabled: true, Notice: not null } && Package?.Manifest is { Notice: not null } m && ExtensionCatalog.NoticeHash(m) != State.Notice;
}

/// <summary>Name und Hinweise einer eingeschalteten Paketquelle für die Oberfläche.</summary>
public sealed record SourceInfo(string Id, string Name, string? Icon, IReadOnlyList<string> Always, string? SetupHint);

/// <summary>
/// Erweiterungen (ab 0.68.5): signierte Dateien, die Bastion eine weitere Paketquelle hinzufügen. Sie liegen im Datenverzeichnis, überstehen
/// also ein neues Image, und gehen beim Verbinden und nach jeder Änderung an die Agents. Server und Agent prüfen beide die Signatur.
/// </summary>
public sealed class ExtensionCatalog(IOptions<TlsOptions> tls, UpdateSigningKey updateKey, IHubContext<AgentHub, IAgentHubClient> hub, InventorySettings inventory, ServerAddresses addresses, ILogger<ExtensionCatalog> logger)
{
    /// <summary>Die Einstellung fasst 4000 Zeichen.</summary>
    public const int Max = 6;
    private const string Key = "extensions";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile IReadOnlyList<InstalledExtension> _all = [];
    /// <summary>Paketverwaltung, die Bastion selbst mitbringt, solange eine Paketquelle für sie an ist. Gesetzt von <see cref="PackageRepositories"/>.</summary>
    internal SourceInfo? BuiltIn { get; set; }
    /// <summary>Wendet an, was Benutzer zur Zuordnung entschieden haben; null = gehört nicht zusammen. Gesetzt von <see cref="PackageTakeovers"/>.</summary>
    internal Func<PackageMatchDto, PackageMatchDto?>? Mapped { get; set; }
    /// <summary>Eine Erweiterung wurde hinzugefügt, geschaltet oder entfernt.</summary>
    internal Func<BastionDbContext, CancellationToken, Task>? Changed { get; set; }

    public IReadOnlyList<InstalledExtension> All => _all;
    /// <summary>Nur für Tests ein anderer Schlüssel.</summary>
    internal string PublicKey { get; init; } = PublisherKey.Base64;
    internal string ServerVersion { get; init; } = AppInfo.Version.Split('+')[0];
    public string Folder => Path.Combine(tls.Value.DataDirectory, "extensions");
    private string FileOf(string id) => Path.Combine(Folder, id + ".bastion-addon");

    public IReadOnlyList<ExtensionOfferDto> Offers => _all.Where(e => e.Active).Select(e => new ExtensionOfferDto(e.State.Id, e.State.Version, e.Package!.Manifest.MinAgent, e.Package.Sha256)).ToList();
    public IReadOnlyList<SourceInfo> Sources => [.. BuiltIn is { } own ? [own] : Array.Empty<SourceInfo>(), .. _all.Where(IsManager).Select(e => e.Package!.Manifest).Select(m => new SourceInfo(m.Id, m.Name, m.Icon, m.Always ?? [], m.SetupHint))];
    /// <summary>Bringt eine eigene Paketverwaltung mit, nicht nur eine weitere Quelle für eine vorhandene.</summary>
    private static bool IsManager(InstalledExtension e) => e.Active && e.Package!.Manifest.Kind == ExtensionPackage.PackageSourceKind;
    public ServerInfoDto ServerInfo => new(AppInfo.Version, updateKey.PublicKeyBase64, Offers, inventory.Minutes, InventorySync: true, UninstallReports: true, Addresses: addresses.Offer);

    /// <summary>Datei für den Download durch einen Agent, nur eingeschaltete.</summary>
    public string? FileFor(string id) => _all.Any(e => e.Active && e.State.Id == id) ? FileOf(id) : null;

    public bool IsSource(string? id) => id is not null && (BuiltIn?.Id == id || _all.Any(e => IsManager(e) && e.State.Id == id));
    public string Label(string source) => BuiltIn is { } own && own.Id == source ? own.Name : _all.FirstOrDefault(e => e.State.Id == source)?.State.Name ?? source;

    /// <summary>Danach räumt <see cref="PackageRepositories.LoadAsync"/> die gespeicherten Stände auf, erst dann sind alle Quellen bekannt.</summary>
    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var json = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        List<ExtensionState> states = [];
        try { if (json is not null) states = JsonSerializer.Deserialize<List<ExtensionState>>(json) ?? []; }
        catch (JsonException) { logger.LogWarning("Die gespeicherten Erweiterungen sind nicht lesbar"); }
        _all = states.Select(Read).ToList();
        foreach (var e in _all.Where(e => e.Problem is not null)) logger.LogWarning("Erweiterung {Name} {Version} läuft nicht: {Problem}", e.State.Name, e.State.Version, e.Problem);
    }

    private InstalledExtension Read(ExtensionState state)
    {
        try
        {
            var package = ExtensionPackage.Open(File.ReadAllBytes(FileOf(state.Id)), PublicKey);
            return new InstalledExtension(state, package, package.Manifest.Id != state.Id ? "Die gespeicherte Datei gehört zu einer anderen Erweiterung." : Misfit(package.Manifest));
        }
        catch (ExtensionException ex) { return new InstalledExtension(state, null, ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new InstalledExtension(state, null, "Die gespeicherte Datei fehlt oder ist nicht lesbar. Bitte die Erweiterung neu hinzufügen."); }
    }

    private string? Misfit(ExtensionManifest m) => m.Kind == ExtensionPackage.PackageSourceKind && ExtensionPackage.Extensible.Contains(m.Id)
        ? $"{m.Name} {m.Version} passt nicht mehr zu dieser Version von Bastion. Bitte eine neuere Fassung einspielen."
        : UpdateSignature.CompareVersions(ServerVersion, m.MinServer) < 0
        ? $"{m.Name} {m.Version} braucht mindestens Bastion {m.MinServer}, hier läuft {ServerVersion}." : null;

    /// <summary>Prüft eine Datei, ohne etwas zu speichern.</summary>
    /// <exception cref="ExtensionException">Mit einem Text für die Oberfläche.</exception>
    public ExtensionPackage Check(byte[] file)
    {
        var package = ExtensionPackage.Open(file, PublicKey);
        return Misfit(package.Manifest) is { } problem ? throw new ExtensionException(problem) : package;
    }

    /// <summary>Fügt eine Erweiterung hinzu oder ersetzt sie. Neue sind ausgeschaltet, ersetzte bleiben, wie sie waren.</summary>
    public async Task<InstalledExtension> AddAsync(BastionDbContext db, byte[] file, string? user, string? repository, CancellationToken ct)
    {
        var package = Check(file);
        var m = package.Manifest;
        await _gate.WaitAsync(ct);
        try
        {
            var old = _all.FirstOrDefault(e => e.State.Id == m.Id)?.State;
            if (old is null && _all.Count >= Max) throw new ExtensionException($"Es sind schon {Max} Erweiterungen vorhanden. Bitte zuerst eine entfernen.");
            var state = new ExtensionState(m.Id, m.Name, m.Version, old?.Enabled == true, DateTimeOffset.UtcNow, user, repository, old?.ConfirmedUtc, old?.ConfirmedBy, old?.Notice);
            Directory.CreateDirectory(Folder);
            var temp = FileOf(m.Id) + ".neu";
            await File.WriteAllBytesAsync(temp, file, ct);
            File.Move(temp, FileOf(m.Id), overwrite: true);
            var added = Read(state);
            await SaveAsync(db, [.. _all.Where(e => e.State.Id != m.Id), added], CancellationToken.None);
            return added;
        }
        finally { _gate.Release(); }
    }

    /// <returns>null, wenn es die Erweiterung nicht (mehr) gibt.</returns>
    /// <exception cref="ExtensionException">Mit einem Text für die Oberfläche.</exception>
    public async Task<InstalledExtension?> SwitchAsync(BastionDbContext db, string id, bool on, bool confirmed, string? user, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_all.FirstOrDefault(e => e.State.Id == id) is not { } entry) return null;
            var state = entry.State with { Enabled = on };
            if (on)
            {
                if (entry.Package is not { } package || entry.Problem is not null) throw new ExtensionException(entry.Problem ?? "Die Erweiterung lässt sich nicht einschalten.");
                if (package.Manifest.Notice is not null && !confirmed) throw new ExtensionException("Bitte zuerst die Bedingungen bestätigen.");
                state = state with { ConfirmedUtc = package.Manifest.Notice is null ? null : DateTimeOffset.UtcNow, ConfirmedBy = package.Manifest.Notice is null ? null : user, Notice = NoticeHash(package.Manifest) };
            }
            var changed = entry with { State = state };
            await SaveAsync(db, _all.Select(e => e.State.Id == id ? changed : e).ToList(), ct);
            return changed;
        }
        finally { _gate.Release(); }
    }

    public async Task<ExtensionState?> RemoveAsync(BastionDbContext db, string id, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_all.FirstOrDefault(e => e.State.Id == id)?.State is not { } state) return null;
            await SaveAsync(db, _all.Where(e => e.State.Id != id).ToList(), ct);
            try { File.Delete(FileOf(id)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("Datei der Erweiterung {Id} nicht gelöscht: {Message}", state.Id, ex.Message); }
            return state;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Schickt die Eckdaten an alle verbundenen Agents. Wer offline ist, bekommt sie beim nächsten Verbinden.</summary>
    public async Task PushAsync()
    {
        try { await hub.Clients.All.ServerInfo(ServerInfo); }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning("Eckdaten nicht an die Agents verteilt: {Message}", ex.Message); }
    }

    private async Task SaveAsync(BastionDbContext db, IReadOnlyList<InstalledExtension> list, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = JsonSerializer.Serialize(list.Select(e => e.State));
        await db.SaveChangesAsync(ct);
        _all = list;
        if (Changed is null) await CleanAsync(db, ct);
        await PushAsync();
        if (Changed is { } changed) await changed(db, ct);
    }

    internal static string NoticeHash(ExtensionManifest m) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(m.Notice))));

    // ---- Angaben aus Quellen, die Bastion nicht (mehr) kennt ----

    /// <summary>Kurzname einer Erweiterung, die nicht eingeschaltet ist, auch als „without:name“ unter „Weitere Quellen“.</summary>
    private bool Unknown(string? source)
    {
        const string without = "without:";
        var id = source?.StartsWith(without, StringComparison.Ordinal) == true ? source[without.Length..] : source;
        return ExtensionPackage.IsId(id) && !IsSource(id);
    }

    /// <summary>Lässt Pakete weg, deren Quelle Bastion nicht kennt, z. B. von einem älteren Agent oder nach dem Ausschalten.</summary>
    public AgentHealthDto Known(AgentHealthDto health)
    {
        if (health.AppUpdateList is not { } list || !list.Any(a => Unknown(a.Source))) return health;
        var known = list.Where(a => !Unknown(a.Source)).ToList();
        return health with { AppUpdateList = known, AppUpdates = health.AppUpdates is { } n ? Math.Max(0, n - (list.Count - known.Count)) : null };
    }

    public UpdateStateDto Known(UpdateStateDto state) => state with
    {
        Available = (state.Available ?? []).Where(u => !Unknown(u.Source)).ToList(),
        Apps = state.Apps?.Where(a => !Unknown(a.Source)).ToList(),
        Managers = state.Managers?.Where(m => !Unknown(m)).ToList(),
        Installable = state.Installable?.Where(m => !Unknown(m)).ToList(),
        Extras = state.Extras?.Where(x => !Unknown(x.Source)).ToList(),
        Failures = state.Failures?.Where(f => !Unknown(f.Source)).ToList(),
        Matches = state.Matches?.Where(m => IsSource(m.Source)).Select(m => Mapped is { } mapped ? mapped(m) : m).OfType<PackageMatchDto>().ToList(),
    };

    /// <summary>Räumt gespeicherte Stände auf, damit Cockpit und Listen gleich stimmen und nicht erst nach dem nächsten Inventar.</summary>
    internal async Task CleanAsync(BastionDbContext db, CancellationToken ct)
    {
        foreach (var a in await db.Agents.AsNoTracking().Where(a => a.HealthJson != null).Select(a => new { a.Id, a.HealthJson }).ToListAsync(ct))
        {
            if (HealthStore.Parse(a.HealthJson) is not { } health || Known(health) is var known && ReferenceEquals(known, health)) continue;
            var json = HealthStore.Serialize(known);
            await db.Agents.Where(x => x.Id == a.Id && x.HealthJson == a.HealthJson).ExecuteUpdateAsync(s => s.SetProperty(x => x.HealthJson, json), ct);
        }
    }
}
