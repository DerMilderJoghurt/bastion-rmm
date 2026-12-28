using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Bastion.Extensions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions.Chocolatey;

/// <summary>
/// Chocolatey mit den Paketquellen, die in Bastion eingetragen sind (ab Agent 0.70.0). Jeder Aufruf nennt sie ausdrücklich, was sonst am
/// Gerät eingetragen ist, bleibt außen vor. choco nimmt bei mehreren Quellen einfach die höchste Version, deshalb entscheidet der Agent
/// selbst, welche Quelle für ein Paket zählt: die erste, die es hat.
/// </summary>
public sealed partial class ChocoSource(IReadOnlyList<ChocoRepository> repositories, Func<HttpClient>? client = null) : IPackageSource
{
    public const string Id = "choco";
    public static readonly string[] Always = ["-y", "--no-progress"];
    /// <summary>1641 und 3010: Es fehlt nur noch ein Neustart.</summary>
    internal static readonly int[] OkCodes = [0, 1641, 3010];
    /// <summary>Größere eigene Quellen liest der Agent nicht am Stück, sondern fragt je Paket.</summary>
    internal const int MaxIndex = 5000;

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._+-]{0,127}\z")] private static partial Regex PackageId();
    [GeneratedRegex(@"^(--?|/)(s|sources?|u|user|p|password|cert|cp|certpassword|proxy[a-z-]*|bypass-?proxy[a-z-]*)([=:].*)?\z|^-[yfxrvd]+[sup]([=:].*)?\z", RegexOptions.IgnoreCase)] private static partial Regex SourceArgument();

    public IReadOnlyList<ChocoRepository> Repositories => repositories;
    /// <summary>Was beim Einrichten der Quellen nicht geklappt hat.</summary>
    public string? Error { get; private set; }

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, (ChocoRepository From, string Version)> _origins = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (DateTime At, Dictionary<string, string>? Packages)> _indexes = new();
    private ChocoCatalog? _catalog;
    private bool _applied;

    internal static string? ChocoPath()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var root = Environment.GetEnvironmentVariable("ChocolateyInstall") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "chocolatey");
        var exe = Path.Combine(root, "bin", "choco.exe");
        return File.Exists(exe) ? exe : null;
    }

    public string? InstalledVersion => Version();

    private static string? Version()
    {
        if (ChocoPath() is not { } exe) return null;
        // bin\choco.exe ist nur der Starter, die Version steht im eigentlichen Programm daneben.
        var real = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(exe))!, "choco.exe");
        var info = FileVersionInfo.GetVersionInfo(File.Exists(real) ? real : exe);
        return (info.ProductVersion ?? info.FileVersion)?.Split('+', ' ', '-')[0] ?? "?";
    }

    /// <summary>Vor 2.0 fragte „choco list“ die Paketquellen ab und nicht das Gerät.</summary>
    private static string[] ListArguments(string? version) => ["list", "-r", "--no-progress", .. version?.Split('.')[0] is "0" or "1" ? new[] { "--local-only" } : []];

    private static async Task<SourceResult> RunAsync(IPackageHost host, TimeSpan timeout, params string[] arguments)
        => ChocoPath() is { } choco ? await host.RunAsync(choco, arguments, timeout, log: false) : new SourceResult(-1, "");

    // ---------- Quellen in Chocolatey eintragen ----------

    /// <summary>
    /// Trägt die Quellen mit eigenem Namen bei Chocolatey ein, denn nur so gehen mehrere mit verschiedener Anmeldung in einem Aufruf. Das
    /// Kennwort verschlüsselt Chocolatey selbst, in seinem Protokoll steht es nicht. Fremde Einträge bleiben, wie sie sind.
    /// </summary>
    public async Task ApplyAsync(IPackageHost host)
    {
        await _gate.WaitAsync();
        try
        {
            if (ChocoPath() is null) return;
            // Wurde Chocolatey seitdem entfernt und neu eingerichtet, sind die Einträge weg, auch wenn sie schon einmal da waren.
            if (_applied && await MissingAsync() is []) return;
            await RemoveAsync(host, repositories.Select(r => r.Source).ToHashSet(StringComparer.OrdinalIgnoreCase));
            string? error = null;
            for (var n = 0; n < repositories.Count; n++)
            {
                var result = await RunAsync(host, TimeSpan.FromMinutes(1), AddArguments(repositories[n], n + 1));
                if (result.ExitCode != 0) error ??= $"{repositories[n].Name} ließ sich nicht eintragen: {LastLine(result.Output)}";
            }
            // Gleich nach dem Einrichten schreibt Chocolatey seine Einstellungen zum ersten Mal. Fehlt danach etwas, kommt es noch einmal dran.
            foreach (var r in error is null ? await MissingAsync() : [])
            {
                host.Log($"[hinweis] {r.Name} fehlt noch in Chocolatey und wird noch einmal eingetragen.");
                await RunAsync(host, TimeSpan.FromMinutes(1), AddArguments(r, repositories.ToList().IndexOf(r) + 1));
            }
            if (error is null && await MissingAsync() is [var still, ..]) error = $"{still.Name} ließ sich nicht eintragen: Chocolatey hat die Quelle nicht übernommen.";
            Error = error;
            _applied = error is null;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Quellen, die in den Einstellungen von Chocolatey fehlen.</summary>
    private async Task<List<ChocoRepository>> MissingAsync() => Config() is { } file && File.Exists(file) ? Missing(repositories, await File.ReadAllTextAsync(file)) : [.. repositories];
    internal static List<ChocoRepository> Missing(IReadOnlyList<ChocoRepository> wanted, string config) => Own(config) is var known ? [.. wanted.Where(r => !known.Contains(r.Source, StringComparer.OrdinalIgnoreCase))] : [];

    private static string? Config() => ChocoPath() is { } choco ? Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(choco))!, "config", "chocolatey.config") : null;

    internal static string[] AddArguments(ChocoRepository r, int priority)
        => ["source", "add", $"--name={r.Source}", $"--source={r.Address}", $"--priority={priority}", .. r.User is null ? Array.Empty<string>() : [$"--user={r.User}", $"--password={r.Password}"]];

    /// <summary>Entfernt Einträge von Bastion, die nicht mehr gebraucht werden.</summary>
    public static async Task RemoveAsync(IPackageHost host, IReadOnlySet<string> keep)
    {
        if (Config() is not { } config || !File.Exists(config)) return;
        foreach (var name in Own(await File.ReadAllTextAsync(config)).Where(n => !keep.Contains(n))) await RunAsync(host, TimeSpan.FromMinutes(1), "source", "remove", $"--name={name}");
    }

    internal static List<string> Own(string config)
    {
        try { return XDocument.Parse(config).Descendants("source").Select(s => (string?)s.Attribute("id") ?? "").Where(id => id.StartsWith(ChocoRepository.Prefix, StringComparison.OrdinalIgnoreCase)).ToList(); }
        catch (XmlException) { return []; }
    }

    private static string LastLine(string s) => s.Replace("\r", "").Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "keine Ausgabe";

    // ---------- Einrichten ----------

    public async Task<string?> SetupAsync(IPackageHost host)
    {
        var problems = new List<string>();
        using var http = client?.Invoke() ?? ChocoFeed.Client();
        foreach (var repository in repositories)
        {
            byte[] package;
            try
            {
                if (await new ChocoFeed(repository, http).DownloadToolAsync(CancellationToken.None) is not { } found) { problems.Add($"{repository.Name}: Das Paket „chocolatey“ liegt dort nicht."); continue; }
                host.Log($"Chocolatey {found.Version} aus {repository.Name}");
                package = found.Package;
            }
            catch (ChocoFeed.FeedException ex) { problems.Add($"{repository.Name}: {ex.Message}"); continue; }
            catch (Exception ex) when (ChocoFeed.IsNetwork(ex, CancellationToken.None)) { problems.Add($"{repository.Name}: {ChocoFeed.Explain(ex)}"); continue; }
            return await InstallAsync(host, package);
        }
        return "Chocolatey ließ sich nicht einrichten. " + string.Join(" ", problems);
    }

    /// <summary>Dieselben Schritte wie im Installationsskript von Chocolatey, nur mit dem Paket aus der eigenen Quelle.</summary>
    private async Task<string?> InstallAsync(IPackageHost host, byte[] package)
    {
        var directory = Path.Combine(host.DataDirectory, "setup");
        try
        {
            ChocoFeed.Unpack(package, directory);
            await File.WriteAllBytesAsync(Path.Combine(directory, "chocolatey.nupkg"), package);
            var script = $$"""
                $ErrorActionPreference = 'Stop'
                Set-ExecutionPolicy Bypass -Scope Process -Force
                $dir = '{{directory.Replace("'", "''")}}'
                & (Join-Path $dir 'tools\chocolateyInstall.ps1')
                $root = [Environment]::GetEnvironmentVariable('ChocolateyInstall', 'Machine')
                if (-not $root) { $root = Join-Path $env:ALLUSERSPROFILE 'chocolatey' }
                $lib = Join-Path $root 'lib\chocolatey'
                New-Item -ItemType Directory -Path $lib -Force | Out-Null
                Copy-Item (Join-Path $dir 'chocolatey.nupkg') $lib -Force
                """;
            var r = await host.PowerShellAsync(script, TimeSpan.FromMinutes(15));
            if (r.ExitCode != 0 || ChocoPath() is null) return "Chocolatey ließ sich nicht installieren: " + LastLine(r.Output);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return $"Chocolatey ließ sich nicht installieren: {ex.Message}"; }
        finally { try { Directory.Delete(directory, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
        // Ein frisches Chocolatey bringt das öffentliche Verzeichnis als Quelle mit. Bastion nutzt nur die eingetragenen Quellen.
        if (!repositories.Any(p => p.Signed)) await RunAsync(host, TimeSpan.FromMinutes(1), "source", "disable", "--name=chocolatey");
        _applied = false;
        await ApplyAsync(host);
        return Error;
    }

    // ---------- Pakete ----------

    private static IEnumerable<string[]> Lines(string output, int fields)
        => output.Replace("\r", "").Split('\n').Select(l => l.Split('|')).Where(f => f.Length >= fields && PackageId().IsMatch(f[0]));

    /// <summary>„choco list -r“: name|version</summary>
    internal static List<(string Id, string Version)> ParseList(string output) => Lines(output, 2).Select(f => (f[0], f[1])).ToList();

    /// <summary>„choco outdated -r“: name|aktuell|verfügbar|angeheftet. Kennt die Quelle ein Paket nicht, steht zweimal dieselbe Version da.</summary>
    internal static Dictionary<string, string> ParseOutdated(string output)
        => Lines(output, 3).Where(f => f[1] != f[2] && !LooseVersion.IsNewer(f[1], f[2])).GroupBy(f => f[0], StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First()[2], StringComparer.OrdinalIgnoreCase);

    /// <summary>Alle Pakete einer eigenen Quelle, damit nicht jedes einzeln erfragt werden muss. null bei Quellen aus Erweiterungen und bei sehr großen.</summary>
    private async Task<Dictionary<string, string>?> IndexAsync(IPackageHost host, ChocoRepository repository)
    {
        if (repository.Signed) return null;
        if (_indexes.TryGetValue(repository.Id, out var known) && DateTime.UtcNow - known.At < TimeSpan.FromMinutes(10)) return known.Packages;
        var result = await RunAsync(host, TimeSpan.FromSeconds(90), "search", "-r", "--no-progress", $"--source={repository.Source}");
        var list = ParseList(result.Output);
        var packages = result.ExitCode == 0 && list.Count < MaxIndex ? list.GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Version, StringComparer.OrdinalIgnoreCase) : null;
        _indexes[repository.Id] = (DateTime.UtcNow, packages);
        return packages;
    }

    private async Task<bool> HasAsync(IPackageHost host, ChocoRepository repository, string package)
        => await IndexAsync(host, repository) is { } index ? index.ContainsKey(package)
            : ParseList((await RunAsync(host, TimeSpan.FromSeconds(60), "search", package, "--exact", "-r", "--no-progress", $"--source={repository.Source}")).Output).Any(p => p.Id.Equals(package, StringComparison.OrdinalIgnoreCase));

    private string? From(ChocoRepository repository) => repositories.Count > 1 ? $"Aus {repository.Name}" : null;

    public async Task<IReadOnlyList<SourcePackage>> ListAsync(IPackageHost host)
    {
        await ApplyAsync(host);
        var installed = ParseList((await RunAsync(host, TimeSpan.FromMinutes(3), ListArguments(InstalledVersion))).Output);
        var open = installed.ToDictionary(p => p.Id, p => (string?)null, StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, (ChocoRepository From, string Version)>(StringComparer.OrdinalIgnoreCase);
        for (var n = 0; n < repositories.Count && open.Count > 0; n++)
        {
            var newer = ParseOutdated((await RunAsync(host, TimeSpan.FromMinutes(5), "outdated", "-r", "--no-progress", $"--source={repositories[n].Source}")).Output);
            foreach (var package in open.Keys.ToList())
            {
                if (newer.TryGetValue(package, out var version)) result[package] = (repositories[n], version);
                // Hat die Quelle das Paket und nichts Neueres, bleibt es dabei, auch wenn eine spätere eine höhere Version führt.
                if (result.ContainsKey(package) || n < repositories.Count - 1 && await HasAsync(host, repositories[n], package)) open.Remove(package);
            }
        }
        foreach (var (package, origin) in result) _origins[package] = origin;
        return installed.Select(p => result.TryGetValue(p.Id, out var r) ? new SourcePackage(p.Id, p.Id, p.Version, r.Version, From(r.From)) : new SourcePackage(p.Id, p.Id, p.Version, null, null)).ToList();
    }

    public async Task<IReadOnlyList<SourcePackage>> SearchAsync(IPackageHost host, string text)
    {
        await ApplyAsync(host);
        var answers = await Task.WhenAll(repositories.Select(async r => (Repository: r, Hits: ParseList((await RunAsync(host, TimeSpan.FromSeconds(35), "search", text, "-r", "--page-size", "40", "--no-progress", $"--source={r.Source}")).Output))));
        var list = new List<SourcePackage>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (repository, hits) in answers)
            foreach (var hit in hits.Where(h => seen.Add(h.Id)))
            {
                list.Add(new SourcePackage(hit.Id, hit.Id, hit.Version, null, From(repository)));
                _origins[hit.Id] = (repository, hit.Version);
            }
        return list.Take(40).ToList();
    }

    public async Task<IReadOnlyList<string>> VersionsAsync(IPackageHost host, string package)
    {
        await ApplyAsync(host);
        var answers = await Task.WhenAll(repositories.Select(async r => ParseList((await RunAsync(host, TimeSpan.FromSeconds(35), "search", package, "--exact", "--all-versions", "-r", "--no-progress", $"--source={r.Source}")).Output)));
        return answers.SelectMany(a => a).Where(p => p.Id.Equals(package, StringComparison.OrdinalIgnoreCase)).Select(p => p.Version).Distinct()
            .Order(Comparer<string>.Create((a, b) => LooseVersion.IsNewer(a, b) ? -1 : LooseVersion.IsNewer(b, a) ? 1 : 0)).ToList();
    }

    /// <summary>Neueste Version eines Pakets aus der ersten Quelle, die es hat. Fehlt die Version, steht daneben, warum.</summary>
    public async Task<(string? Version, string? Problem)> NewestAsync(IPackageHost host, string package)
    {
        await ApplyAsync(host);
        foreach (var repository in repositories)
        {
            var result = await RunAsync(host, TimeSpan.FromSeconds(60), "search", package, "--exact", "-r", "--no-progress", $"--source={repository.Source}");
            if (ParseList(result.Output).Find(p => p.Id.Equals(package, StringComparison.OrdinalIgnoreCase)).Version is { } version)
            {
                _origins[package] = (repository, version);
                return (version, null);
            }
            // 2 heißt „nichts gefunden“. Antwortet eine Quelle nicht, zählt keine spätere, sonst käme das Paket aus der falschen.
            if (result.ExitCode is not (0 or 2)) return (null, $"{repository.Name}: {LastLine(result.Output)}");
        }
        return (null, $"Das Paket „{package}“ liegt in keiner Paketquelle.");
    }

    /// <summary>Quelle und Anmeldung bestimmt Bastion, sonst käme über einen Parameter doch eine fremde Quelle dazu.</summary>
    internal static bool SetsSource(IEnumerable<string> arguments) => arguments.Any(a => SourceArgument().IsMatch(a) || a.Contains("chocolatey.org", StringComparison.OrdinalIgnoreCase));

    public SourceCommand? Command(string verb, string package, string? version, IReadOnlyList<string> more)
        => ChocoPath() is { } choco && verb is "install" or "upgrade" or "uninstall" && !SetsSource(more) ? new SourceCommand(choco, Arguments(verb, package, version, more), OkCodes) : null;

    internal string[] Arguments(string verb, string package, string? version, IReadOnlyList<string> more)
        => [verb, package, .. verb == "uninstall" ? version is null ? Array.Empty<string>() : ["--version", version] : From(package, version), .. Always,
            .. more.Where(a => a is not ("--yes" or "--confirm") && !Always.Contains(a))];

    /// <summary>
    /// Quellen für dieses Paket: die, aus der es kommt, und dahinter die folgenden, falls es Abhängigkeiten nur dort gibt. Bei mehreren steht
    /// die Version fest, sonst nähme choco eine höhere aus einer späteren Quelle.
    /// </summary>
    private string[] From(string package, string? version)
    {
        var sources = repositories;
        if (version is null && repositories.Count > 1 && _origins.TryGetValue(package, out var origin))
        {
            sources = repositories.SkipWhile(r => r != origin.From).ToList();
            version = origin.Version;
        }
        return [.. version is null ? Array.Empty<string>() : ["--version", version], $"--source={string.Join(';', sources.Select(r => r.Source))}"];
    }

    // ---------- Vergleich und Übernahme ----------

    /// <summary>„choco info“ aus der ersten Quelle, die das Paket hat.</summary>
    private async Task<string> InfoAsync(IPackageHost host, string package)
    {
        foreach (var repository in repositories)
        {
            if (await IndexAsync(host, repository) is { } index && !index.ContainsKey(package)) continue;
            var output = (await RunAsync(host, TimeSpan.FromSeconds(60), "info", package, "--no-progress", "--no-color", $"--source={repository.Source}")).Output;
            if (ChocoCatalog.RawVersion(output, package) is { } version) _origins[package] = (repository, version);
            else if (ChocoCatalog.ParseInfo(output, package) is { Title: null }) continue;
            return output;
        }
        return "0 packages found.";
    }

    /// <summary>Mit anderen Quellen stimmen die gemerkten Antworten nicht mehr, deshalb gehört ihre Reihenfolge zum Dateinamen.</summary>
    private ChocoCatalog Catalog(IPackageHost host)
    {
        if (_catalog is not null) return _catalog;
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', repositories.Select(r => r.Address)))))[..12];
        var file = Path.Combine(host.DataDirectory, $"catalog-{key}.json");
        foreach (var old in Directory.GetFiles(host.DataDirectory, "catalog-*.json").Where(f => f != file)) try { File.Delete(old); } catch (IOException) { }
        return _catalog = new ChocoCatalog(file, package => InfoAsync(host, package));
    }

    public async Task<SourceComparison> CompareAsync(IPackageHost host, IReadOnlyList<SourcePackage> packages)
    {
        await ApplyAsync(host);
        var catalog = Catalog(host);
        foreach (var repository in repositories) if (await IndexAsync(host, repository) is { } index) catalog.Exists(index.Keys);
        var programs = host.Programs();
        var note = await catalog.RefreshAsync(programs, packages, (n, all) => host.Progress($"Programme werden mit Chocolatey verglichen ({n} von {all}) …"));
        return new SourceComparison(catalog.Matches(programs, packages), Error ?? note);
    }

    public async Task<string?> AdoptAsync(IPackageHost host, string package, IReadOnlyList<SourcePackage> packages)
    {
        if (ChocoPath() is not { } choco) return "Chocolatey ist nicht installiert.";
        await ApplyAsync(host);
        var catalog = Catalog(host);
        if (await catalog.UpdateAsync(package) is { } error) return error;
        return await catalog.AdoptAsync(package, host.Programs, packages,
            async args => (await host.RunAsync(choco, [.. args, .. From(package, null)], TimeSpan.FromMinutes(60), log: true)).ExitCode, host.Log);
    }
}
