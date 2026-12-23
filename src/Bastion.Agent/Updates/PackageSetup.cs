using Bastion.Agent.Actions;
using Bastion.Agent.Actions.Chocolatey;
using Bastion.Agent.Services;
using Bastion.Extensions;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Updates;

/// <summary>
/// Paketquellen aus Bastion für Chocolatey (ab 0.70.0, nur Windows). Ohne Quelle nutzt der Agent Chocolatey nicht. Die Zugangsdaten bleiben
/// im Arbeitsspeicher und kommen bei jedem Verbinden neu, dauerhaft kennt sie nur Chocolatey selbst.
/// </summary>
public sealed class PackageSetup(IOptions<AgentOptions> options, UpdateManager updates, ILogger<PackageSetup> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile PackageSetupDto? _wanted;
    private volatile IReadOnlyDictionary<string, ExtensionRepository> _signed = new Dictionary<string, ExtensionRepository>();
    private volatile ChocoSource? _choco;

    private string Folder => Path.Combine(options.Value.DataDirectory, ChocoSource.Id);

    /// <summary>Stand für das Inventar; null, solange keine Paketquelle gilt.</summary>
    public PackageToolDto? Status()
    {
        if (_choco is not { } choco || PackageSources.BuiltIn is not { } source) return null;
        var s = source.Status;
        return new PackageToolDto(ChocoSource.Id, s.ToolVersion, choco.Repositories.Select(r => r.Id).ToList(), choco.Error, s.SelfUpdatedUtc, s.SelfUpdatedFrom);
    }

    public void Configure(PackageSetupDto wanted)
    {
        _wanted = wanted;
        Start();
    }

    /// <summary>Quellen aus geladenen, also geprüften Erweiterungen.</summary>
    public void Signed(IReadOnlyDictionary<string, ExtensionRepository> repositories)
    {
        _signed = repositories;
        Start();
    }

    private void Start()
    {
        if (!OperatingSystem.IsWindows() || _wanted is null) return;
        _ = Task.Run(async () =>
        {
            try { await SyncAsync(); }
            catch (Exception ex) { logger.LogWarning(ex, "Paketquellen nicht übernommen"); }
        });
    }

    private async Task SyncAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var repositories = Resolve(_wanted!.Chocolatey, _signed, (name, problem) => logger.LogWarning("Paketquelle {Name} übergangen: {Problem}", name, problem));
            var before = _choco?.Repositories ?? [];
            if (repositories.SequenceEqual(before))
            {
                // Beim Start ist noch nichts eingerichtet, ein früherer Lauf kann aber Einträge hinterlassen haben.
                if (_choco is null) await ChocoSource.RemoveAsync(new SetupHost(Folder), new HashSet<string>());
                else await _choco.ApplyAsync(new SetupHost(Folder));
                return;
            }
            if (repositories.Count == 0)
            {
                (PackageSources.BuiltIn, _choco) = (null, null);
                await ChocoSource.RemoveAsync(new SetupHost(Folder), new HashSet<string>());
                logger.LogInformation("Chocolatey ist aus, es gilt keine Paketquelle mehr");
            }
            else
            {
                var choco = new ChocoSource(repositories);
                await choco.ApplyAsync(new SetupHost(Folder));
                (PackageSources.BuiltIn, _choco) = (new PackageSource(Manifest, "", choco, Folder), choco);
                if (choco.Error is { } error) logger.LogWarning("Paketquellen für Chocolatey: {Message}", error);
                logger.LogInformation("Paketquellen für Chocolatey: {Names}", string.Join(", ", repositories.Select(r => r.Name)));
            }
            updates.SourcesChanged();
        }
        finally { _gate.Release(); }
    }

    /// <summary>Eine Adresse vom Server gilt nur, wenn sie erlaubt ist. Der Agent prüft das selbst, nicht nur der Server.</summary>
    internal static List<ChocoRepository> Resolve(IReadOnlyList<PackageRepositoryDto> wanted, IReadOnlyDictionary<string, ExtensionRepository> signed, Action<string, string> skipped)
    {
        var list = new List<ChocoRepository>();
        foreach (var r in wanted.Where(r => r.Id.Length is > 0 and <= 32 && r.Id.All(c => char.IsAsciiDigit(c) || char.IsAsciiLetterLower(c))).DistinctBy(r => r.Id))
        {
            if (r.Extension is { } extension)
            {
                // Noch nicht geladen: Danach meldet sich der ExtensionInstaller.
                if (signed.TryGetValue(extension, out var known) && known.Manager == ChocoSource.Id) list.Add(new ChocoRepository(r.Id, known.Name, known.Address, null, null, Signed: true));
            }
            else if (PackageAddress.Problem(r.Address) is { } problem) skipped(r.Name, problem);
            else list.Add(new ChocoRepository(r.Id, r.Name, r.Address!, string.IsNullOrEmpty(r.User) ? null : r.User, r.Password, Signed: false));
        }
        return list;
    }

    internal static ExtensionManifest Manifest { get; } = new(1, ExtensionPackage.Api, "built-in", ChocoSource.Id, "Chocolatey", InventoryCollector.AgentVersion, "0.68.6", "0.70.0", null,
        "Paketverwaltung für Windows", Always: ChocoSource.Always, SelfPackage: "chocolatey");

    /// <summary>Prüft eine Paketquelle von diesem Gerät aus. Die Args enthalten Zugangsdaten und dürfen nie ins Log.</summary>
    public async Task<AgentActionResult> TestAsync(IReadOnlyDictionary<string, string> args)
    {
        PackageRepositoryDto? wanted = null;
        try { wanted = System.Text.Json.JsonSerializer.Deserialize<PackageRepositoryDto>(args.GetValueOrDefault("repository") ?? "null"); }
        catch (System.Text.Json.JsonException) { }
        if (wanted is null) return new AgentActionResult(false, "Der Auftrag ist unvollständig.");
        string? problem = null;
        if (Resolve([wanted], _signed, (_, p) => problem = p) is not [var repository])
            return new AgentActionResult(false, problem ?? "Die Erweiterung ist auf diesem Gerät noch nicht geladen.");
        using var http = ChocoFeed.Client();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        try
        {
            var outcome = await new ChocoFeed(repository, http).TestAsync(limit.Token);
            return new AgentActionResult(outcome.Ok, outcome.Message);
        }
        catch (OperationCanceledException) { return new AgentActionResult(false, "Keine Antwort innerhalb der Zeit."); }
    }

    /// <summary>Beim Deinstallieren des Agents: Einträge und Zugangsdaten aus Chocolatey entfernen.</summary>
    public async Task ReleaseAsync()
    {
        if (OperatingSystem.IsWindows()) await ChocoSource.RemoveAsync(new SetupHost(Folder), new HashSet<string>());
    }

    private sealed class SetupHost(string folder) : IPackageHost
    {
        public string DataDirectory => folder;
        public async Task<SourceResult> RunAsync(string file, IReadOnlyList<string> arguments, TimeSpan timeout, bool log)
        {
            var (code, output) = await AppManagers.RunAsync(file, [.. arguments], timeout);
            return new SourceResult(code, output);
        }
        public Task<SourceResult> PowerShellAsync(string script, TimeSpan timeout) => throw new NotSupportedException();
        public IReadOnlyList<SourceProgram> Programs() => [];
        public void Progress(string text) { }
        public void Log(string text) { }
    }
}
