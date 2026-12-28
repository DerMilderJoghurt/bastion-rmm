using System.Runtime.Loader;
using System.Text.Json;
using Bastion.Extensions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Paketverwaltungen neben winget: Chocolatey, sobald eine Paketquelle dafür gilt (<see cref="Updates.PackageSetup"/>), und die aus
/// Erweiterungen (<see cref="Updates.ExtensionInstaller"/>).
/// </summary>
public static class PackageSources
{
    private static volatile IReadOnlyList<PackageSource> _extensions = [];
    private static volatile PackageSource? _builtIn;

    public static IReadOnlyList<PackageSource> Extensions { get => _extensions; internal set => _extensions = value; }
    public static PackageSource? BuiltIn { get => _builtIn; internal set => _builtIn = value; }
    public static IReadOnlyList<PackageSource> Active => _builtIn is { } own ? [own, .. _extensions.Where(s => s.Id != own.Id)] : _extensions;

    public static PackageSource? Find(string? id) => Active.FirstOrDefault(s => s.Id == id);

    /// <summary>Kennung der Übernahme eines vorhandenen Programms: „takeover:quelle/paket“.</summary>
    public const string TakeoverPrefix = "takeover:";
    /// <summary>Quelle der Einträge unter „Weitere Quellen“, die sich übernehmen lassen: „without:quelle“.</summary>
    public const string WithoutPrefix = "without:";

    public static (PackageSource Source, string Package)? Takeover(string id)
        => id.StartsWith(TakeoverPrefix, StringComparison.Ordinal) && id[TakeoverPrefix.Length..].Split('/', 2) is [var source, var package]
            && Find(source) is { } found && ExtensionPackage.IsPackage(package) ? (found, package) : null;

    public static IEnumerable<ExtraUpdateDto> Extras(IEnumerable<PackageMatchDto> matches)
        => matches.Where(m => m is { Newer: true, Managed: false, Elsewhere: null } && Find(m.Source) is not null).Select(m => new ExtraUpdateDto($"{TakeoverPrefix}{m.Source}/{m.Package}", m.Name, WithoutPrefix + m.Source,
            m.Installed, m.Version, "takeover", $"Nicht über {Find(m.Source)!.Manifest.Name} installiert. Passendes Paket: {m.Package}.", App: m.App));
}

/// <summary>Eine geladene Erweiterung. Übersetzt zwischen ihrer Schnittstelle und den Typen von Bastion.</summary>
public sealed class PackageSource
{
    private readonly IPackageSource _source;
    private readonly Host _host;
    private readonly string _stateFile;
    private SelfUpdate? _self;

    private sealed record SelfUpdate(DateTimeOffset At, string From);

    public ExtensionManifest Manifest { get; }
    public string Sha256 { get; }
    public string Id => Manifest.Id;

    internal PackageSource(ExtensionManifest manifest, string sha256, IPackageSource source, string directory, Func<IReadOnlyList<SoftwareDto>>? programs = null)
    {
        (Manifest, Sha256, _source) = (manifest, sha256, source);
        Directory.CreateDirectory(directory);
        _host = new Host(this, directory, programs ?? (() => SoftwareActions.Collect() ?? []));
        _stateFile = Path.Combine(directory, "self-update.json");
        try { if (File.Exists(_stateFile)) _self = JsonSerializer.Deserialize<SelfUpdate>(File.ReadAllText(_stateFile)); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
    }

    /// <summary>Lädt die Programmdatei aus dem geprüften Paket direkt aus dem Speicher, auf der Platte lässt sich dazwischen also nichts austauschen.</summary>
    internal static PackageSource Load(ExtensionPackage package, string directory)
    {
        var context = new AssemblyLoadContext("bastion-extension-" + package.Manifest.Id, isCollectible: true);
        var type = context.LoadFromStream(new MemoryStream(package.Assembly)).GetType(package.Manifest.Entry!);
        if (type is null || Activator.CreateInstance(type) is not IPackageSource source) throw new ExtensionException($"In der Erweiterung fehlt die Klasse {package.Manifest.Entry}.");
        return new PackageSource(package.Manifest, package.Sha256, source, directory);
    }

    public string? ToolVersion { get { try { return _source.InstalledVersion; } catch (Exception) { return null; } } }
    public bool IsInstalled => ToolVersion is not null;
    public ExtensionStatusDto Status => new(Id, Manifest.Version, ToolVersion, null, _self?.At, _self?.From);

    /// <summary>Gilt für den laufenden Auftrag: Ausgabe und Fortschritt.</summary>
    internal void Attach(OutputLog output, Action<string> progress) => (_host.Output, _host.Report) = (output, progress);

    public Task<string?> SetupAsync() => _source.SetupAsync(_host);

    private AppVersionDto App(SourcePackage p) => new(p.Name, p.Id, p.Version, string.IsNullOrEmpty(p.Available) ? null : p.Available, Id, Description: p.Description);
    private static SourcePackage Package(AppVersionDto a) => new(a.Id, a.Name, a.Version, a.Available, a.Description);
    private IReadOnlyList<SourcePackage> Own(IReadOnlyList<AppVersionDto> apps) => apps.Where(a => a.Source == Id).Select(Package).ToList();

    public async Task<List<AppVersionDto>> ListAsync()
        => (await _source.ListAsync(_host)).Where(p => ExtensionPackage.IsPackage(p.Id)).Select(App)
            // Das eigene Paket ist nur interessant, solange es veraltet ist.
            .Where(a => a.Available is not null || !IsSelf(a.Id)).ToList();

    public async Task<List<AppVersionDto>> SearchAsync(string text)
        => (await _source.SearchAsync(_host, text)).Where(p => ExtensionPackage.IsPackage(p.Id)).Take(40).Select(App).ToList();

    /// <summary>Neueste Version der Paketverwaltung selbst, sonst warum sie nicht zu erfahren war.</summary>
    public async Task<(string? Version, string? Problem)> NewestSelfAsync()
    {
        if (_source is Chocolatey.ChocoSource choco) return await choco.NewestAsync(_host, Manifest.SelfPackage!);
        var versions = await _source.VersionsAsync(_host, Manifest.SelfPackage!);
        return versions.Aggregate((string?)null, (best, v) => best is null || LooseVersion.IsNewer(v, best) ? v : best) is { } newest ? (newest, null) : (null, "Die Paketquelle nennt keine Version.");
    }

    public Task<IReadOnlyList<string>> VersionsAsync(string package) => _source.VersionsAsync(_host, package);

    public PackageCommand? Command(string verb, string package, string? version, IReadOnlyList<string> more)
        => _source.Command(verb, package, version, more) is { } c ? new PackageCommand(c.File, [.. c.Arguments], Id, c.OkCodes.Contains) : null;

    public bool IsSelf(string package) => package.Equals(Manifest.SelfPackage, StringComparison.OrdinalIgnoreCase);

    internal void SelfUpdated(string from)
    {
        _self = new SelfUpdate(DateTimeOffset.UtcNow, from);
        try { File.WriteAllText(_stateFile, JsonSerializer.Serialize(_self)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public async Task<(List<PackageMatchDto> Matches, string? Note)> CompareAsync(IReadOnlyList<AppVersionDto> apps)
    {
        _host.Others = apps.Where(a => a.Source != Id && a.Note is null).ToList();
        var result = await _source.CompareAsync(_host, Own(apps));
        return (result.Matches.Where(m => ExtensionPackage.IsPackage(m.Package)).Select(m => new PackageMatchDto(Id, m.Program, m.Package, m.Name, m.Installed, m.Latest, m.Sure, m.Newer, m.Managed, m.Title, m.Managed ? null : _host.Others.FirstOrDefault(o => SameProgram(o, m.Name))?.Source)).ToList(), result.Note);
    }

    public Task<string?> AdoptAsync(string package, IReadOnlyList<AppVersionDto> apps)
    {
        _host.Others = apps.Where(a => a.Source != Id && a.Note is null).ToList();
        return _source.AdoptAsync(_host, package, Own(apps));
    }

    private sealed class Host(PackageSource owner, string directory, Func<IReadOnlyList<SoftwareDto>> programs) : IPackageHost
    {
        public OutputLog? Output { get; set; }
        public Action<string>? Report { get; set; }
        /// <summary>Programme, die eine andere Quelle aktualisieren kann.</summary>
        public IReadOnlyList<AppVersionDto> Others { get; set; } = [];

        public string DataDirectory => directory;
        public void Progress(string text) => Report?.Invoke(text);
        public void Log(string text) => Output?.Line(text);

        public async Task<SourceResult> RunAsync(string file, IReadOnlyList<string> arguments, TimeSpan timeout, bool log)
        {
            if (log) Output?.Line($"[start] {owner.Id} {string.Join(' ', arguments)}");
            var (code, output) = await AppManagers.RunAsync(file, [.. arguments], timeout, log: log ? Output : null);
            if (log) Output?.Line($"[ende] Exit-Code {code}");
            return new SourceResult(code, output);
        }

        public async Task<SourceResult> PowerShellAsync(string script, TimeSpan timeout)
        {
            var r = await PowerShellRunner.RunAsync(script, timeout: timeout);
            return new SourceResult(r.ExitCode, r.ExitCode != 0 && r.Error.Length > 0 ? r.Error : r.Output);
        }

        public IReadOnlyList<SourceProgram> Programs()
            => programs().Select(p => new SourceProgram(p.Id, p.Name, p.Version, p.Publisher, p.Scope == "machine", Others.Any(o => SameProgram(o, p.Name)))).ToList();
    }

    /// <summary>Dieselbe Regel wie in der Software-Liste (inventory.js, appMatch).</summary>
    internal static bool SameProgram(AppVersionDto app, string program)
    {
        var (n, name) = (Plain(program), Plain(app.Name.TrimEnd('…')));
        return name == n || Plain(app.Id) == n || name.Length >= 8 && (n.StartsWith(name, StringComparison.Ordinal) || n.Length >= 8 && name.StartsWith(n, StringComparison.Ordinal));
        static string Plain(string text) => new(text.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
    }
}
