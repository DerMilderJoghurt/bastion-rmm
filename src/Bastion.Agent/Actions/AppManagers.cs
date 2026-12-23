using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging;

namespace Bastion.Agent.Actions;

/// <summary>
/// Anwendungs-Updates unter Windows über winget und Chocolatey (ab 0.22.0); Linux und macOS siehe <see cref="UnixPackages"/>.
/// Der Agent läuft als SYSTEM: winget wird direkt aus dem App-Installer-Paket gestartet und sieht nur maschinenweite Installationen.
/// </summary>
/// <summary>Ein Paket-Befehl: Programm, Argumente, Werkzeugname für Meldungen und welche Exit-Codes Erfolg bedeuten.</summary>
public sealed record PackageCommand(string File, string[] Args, string Tool, Func<int, bool> IsOk, IReadOnlyDictionary<string, string>? Env = null)
{
    /// <summary>Kurzform für die erste Zeile der Ausgabe.</summary>
    public string Display => Tool + " " + string.Join(' ', Args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
}

public static partial class AppManagers
{
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.+_-]{0,127}$")] private static partial Regex PackageId();

    /// <summary>winget.exe aus dem neuesten Microsoft.DesktopAppInstaller-Paket (für SYSTEM nicht im PATH).</summary>
    public static string? WingetPath()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
        try
        {
            var arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64";
            var dir = Directory.GetDirectories(apps, $"Microsoft.DesktopAppInstaller_*_{arch}__8wekyb3d8bbwe")
                .OrderByDescending(d => Version.TryParse(Path.GetFileName(d).Split('_')[1], out var v) ? v : new Version(0, 0)).FirstOrDefault();
            var exe = dir is null ? null : Path.Combine(dir, "winget.exe");
            return exe is not null && File.Exists(exe) ? exe : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static string? ChocoPath()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var root = Environment.GetEnvironmentVariable("ChocolateyInstall") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "chocolatey");
        var exe = Path.Combine(root, "bin", "choco.exe");
        return File.Exists(exe) ? exe : null;
    }

    /// <summary>Updates, die winget zeigt, aber nicht einspielen kann.</summary>
    internal static UpdateNotes Notes { get; } = new(Path.Combine(AgentPaths.DefaultDataDirectory(), "winget-notes.json"));

    public static async Task<(List<AppVersionDto> Apps, List<string> Managers)> ScanAsync(ILogger logger)
    {
        if (!OperatingSystem.IsWindows()) return (await UnixPackages.ScanAsync(), UnixPackages.Managers());
        var apps = new List<AppVersionDto>();
        var managers = new List<string>();
        if (WingetPath() is { } winget)
        {
            managers.Add("winget");
            var (code, output) = await RunAsync(winget, ["list", "--accept-source-agreements", "--disable-interactivity"], TimeSpan.FromMinutes(5));
            if (code == 0 || output.Contains("---")) apps.AddRange(Notes.Apply(ParseWingetTable(output).Where(a => a.Source == "winget")));
            else logger.LogInformation("winget list meldet {Code}", code);
        }
        if (ChocoPath() is { } choco)
        {
            managers.Add("choco");
            var (_, installed) = await RunAsync(choco, ["list", "-r", "--no-progress"], TimeSpan.FromMinutes(3));
            var (_, outdated) = await RunAsync(choco, ["outdated", "-r", "--no-progress"], TimeSpan.FromMinutes(5));
            apps.AddRange(ParseChoco(installed, outdated));
        }
        return (apps, managers);
    }

    /// <summary>
    /// Tabelle aus „winget list“: Kopfzeile, Strichlinie, Zeilen. Spaltenanfänge aus der Kopfzeile
    /// (Name, Id, Version, Verfügbar, Quelle – sprachunabhängig, nur die Lage zählt).
    /// </summary>
    internal static List<AppVersionDto> ParseWingetTable(string output)
    {
        var lines = output.Replace("\r", "").Split('\n').Select(l => l.Contains('\b') ? l[(l.LastIndexOf('\b') + 1)..] : l).ToList();
        var dash = lines.FindIndex(l => l.Length > 10 && l.Trim().All(c => c == '-'));
        if (dash < 1) return [];
        var head = lines[dash - 1];
        // Fortschrittsanzeige vor der Kopfzeile abschneiden.
        var cut = head.IndexOf("Name", StringComparison.OrdinalIgnoreCase);
        if (cut > 0) head = head[cut..];
        var starts = Regex.Matches(head, @"(?<=^|\s)\S").Select(m => m.Index).ToList();
        if (starts.Count < 4) return [];
        string Col(string line, int i)
        {
            if (starts[i] >= line.Length) return "";
            var end = i + 1 < starts.Count ? Math.Min(starts[i + 1], line.Length) : line.Length;
            return line[starts[i]..end].Trim();
        }
        var five = starts.Count >= 5;
        var list = new List<AppVersionDto>();
        foreach (var raw in lines.Skip(dash + 1))
        {
            var line = cut > 0 && raw.Length > cut ? raw : raw;
            if (line.Trim().Length == 0 || Regex.IsMatch(line, @"^\d+\s")) continue;
            var name = Col(line, 0); var id = Col(line, 1); var version = Col(line, 2);
            var available = five ? Col(line, 3) : ""; var source = Col(line, five ? 4 : 3);
            if (!five) { source = available; available = ""; }
            if (id.Length == 0 || !PackageId().IsMatch(id)) continue;
            list.Add(new AppVersionDto(name.TrimEnd('…'), id, version, available.Length > 0 ? available : null, source.Length > 0 ? source : "-"));
        }
        return list;
    }

    /// <summary>„choco list -r“ (name|version) und „choco outdated -r“ (name|aktuell|verfügbar|angeheftet).</summary>
    internal static List<AppVersionDto> ParseChoco(string installed, string outdated)
    {
        var upd = outdated.Replace("\r", "").Split('\n').Select(l => l.Split('|')).Where(f => f.Length >= 3 && PackageId().IsMatch(f[0]))
            .GroupBy(f => f[0], StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First()[2], StringComparer.OrdinalIgnoreCase);
        return installed.Replace("\r", "").Split('\n').Select(l => l.Split('|')).Where(f => f.Length >= 2 && PackageId().IsMatch(f[0]))
            .Where(f => !f[0].Equals("chocolatey", StringComparison.OrdinalIgnoreCase) || upd.ContainsKey(f[0]))
            .Select(f => new AppVersionDto(f[0], f[0], f[1], upd.GetValueOrDefault(f[0]), "choco")).ToList();
    }

    /// <summary>Microsoft 365 bzw. Office (ab 0.67.0). Ob es veraltet ist, entscheidet der Server, der die neuesten Versionen je Kanal kennt.</summary>
    public const string OfficeId = "office:c2r";

    public static bool ValidId(string id) => id == OfficeId || id.Split(':', 2) is [var m, var p]
        && (m is "winget" or "choco" && PackageId().IsMatch(p) || UnixPackages.Names.Contains(m) && UnixPackages.ValidName(p));

    /// <summary>Suche in winget bzw. Chocolatey (höchstens 40 Treffer).</summary>
    public static async Task<AgentActionResult> SearchAsync(IReadOnlyDictionary<string, string> args)
    {
        var manager = args.GetValueOrDefault("manager") ?? "";
        var q = (args.GetValueOrDefault("q") ?? "").Trim();
        if (q.Length is < 2 or > 64 || q.Any(c => char.IsControl(c) || c is '"' or '|' or '&' or '<' or '>' or '^' or '%')) return new AgentActionResult(false, "Ungültiger Suchbegriff.");
        if (UnixPackages.Names.Contains(manager)) return await UnixPackages.SearchAsync(manager, q);
        List<AppVersionDto> hits;
        if (manager == "winget")
        {
            if (WingetPath() is not { } winget) return new AgentActionResult(false, "winget ist auf diesem Gerät nicht vorhanden.");
            var (_, output) = await RunAsync(winget, ["search", q, "--source", "winget", "--count", "40", "--accept-source-agreements", "--disable-interactivity"], TimeSpan.FromSeconds(38));
            hits = ParseWingetTable(output).Select(a => a with { Available = null, Source = "winget" }).ToList();
        }
        else if (manager == "choco")
        {
            if (ChocoPath() is not { } choco) return new AgentActionResult(false, "Chocolatey ist auf diesem Gerät nicht installiert.");
            var (_, output) = await RunAsync(choco, ["search", q, "-r", "--page-size", "40", "--no-progress"], TimeSpan.FromSeconds(38));
            hits = output.Replace("\r", "").Split('\n').Select(l => l.Split('|')).Where(f => f.Length >= 2 && PackageId().IsMatch(f[0]))
                .Take(40).Select(f => new AppVersionDto(f[0], f[0], f[1], null, "choco")).ToList();
        }
        else return new AgentActionResult(false, "Unbekannte Quelle.");
        return new AgentActionResult(true, $"{hits.Count} Treffer", System.Text.Json.JsonSerializer.Serialize(hits, System.Text.Json.JsonSerializerOptions.Web));
    }

    public static Task<string?> InstallAsync(string id, OutputLog? log = null) => RunPackageAsync(id, "install", log);
    public static Task<string?> UninstallAsync(string id) => RunPackageAsync(id, "uninstall");
    public static Task<string?> UpgradeAsync(string id, OutputLog? log = null) => RunPackageAsync(id, "upgrade", log);

    /// <summary>Paket-Manager, die auf diesem Gerät fehlen und sich nachinstallieren lassen.</summary>
    public static List<string> Installable()
    {
        if (!OperatingSystem.IsWindows()) return UnixPackages.Installable();
        var list = new List<string>();
        if (ChocoPath() is null) list.Add("choco");
        // winget (App Installer) läuft ab Windows 10 1809 bzw. Server 2019 (Build 17763).
        if (WingetPath() is null && Environment.OSVersion.Version.Build >= 17763) list.Add("winget");
        return list;
    }

    /// <summary>
    /// winget für alle Benutzer bereitstellen (Add-AppxProvisionedPackage) aus dem offiziellen Release von microsoft/winget-cli:
    /// App-Installer-Paket, Lizenzdatei und Abhängigkeiten (VCLibs, UI.Xaml) für die eigene Architektur.
    /// </summary>
    public static async Task<string?> InstallWingetAsync()
    {
        const string script = """
            $ErrorActionPreference = 'Stop'
            $ProgressPreference = 'SilentlyContinue'
            [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.ServicePointManager]::SecurityProtocol -bor 3072
            $rel = Invoke-RestMethod -UseBasicParsing 'https://api.github.com/repos/microsoft/winget-cli/releases/latest' -Headers @{ 'User-Agent' = 'Bastion-Agent' }
            $dir = Join-Path $env:TEMP ('bastion-winget-' + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $dir | Out-Null
            try {
                function Get-Asset([string]$pattern) {
                    $a = $rel.assets | Where-Object { $_.name -like $pattern } | Select-Object -First 1
                    if (-not $a) { throw "Im winget-Release fehlt $pattern." }
                    $p = Join-Path $dir $a.name
                    Invoke-WebRequest -UseBasicParsing -Uri $a.browser_download_url -OutFile $p
                    $p
                }
                $bundle = Get-Asset '*.msixbundle'
                $license = Get-Asset '*License1.xml'
                $deps = Get-Asset 'DesktopAppInstaller_Dependencies.zip'
                Expand-Archive -Path $deps -DestinationPath (Join-Path $dir 'deps')
                $arch = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'arm64' } else { 'x64' }
                $depFiles = @(Get-ChildItem (Join-Path $dir 'deps') -Recurse -Include *.appx, *.msix | Where-Object { $_.FullName -match "\$arch\" } | ForEach-Object FullName)
                Add-AppxProvisionedPackage -Online -PackagePath $bundle -DependencyPackagePath $depFiles -LicensePath $license | Out-Null
            } finally { Remove-Item -Path $dir -Recurse -Force -ErrorAction SilentlyContinue }
            """;
        var r = await PowerShellRunner.RunAsync(script, timeout: TimeSpan.FromMinutes(15));
        if (r.ExitCode == 0) await Task.Delay(TimeSpan.FromSeconds(3));
        return r.ExitCode == 0 && WingetPath() is not null ? null : "winget ließ sich nicht installieren: " + (r.Error.Length > 0 ? r.Error : LastLine(r.Output));
    }

    /// <summary>Chocolatey über das offizielle Installationsskript einrichten.</summary>
    public static async Task<string?> InstallChocolateyAsync()
    {
        const string script = """
            Set-ExecutionPolicy Bypass -Scope Process -Force
            [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.ServicePointManager]::SecurityProtocol -bor 3072
            Invoke-Expression ((New-Object System.Net.WebClient).DownloadString('https://community.chocolatey.org/install.ps1'))
            """;
        var r = await PowerShellRunner.RunAsync(script, timeout: TimeSpan.FromMinutes(15));
        return r.ExitCode == 0 && ChocoPath() is not null ? null : "Chocolatey ließ sich nicht installieren: " + (r.Error.Length > 0 ? r.Error : LastLine(r.Output));
    }

    /// <summary>Eine Anwendung aktualisieren; id = "winget:Paket.Id" oder "choco:paket". Gibt die Fehlermeldung zurück oder null.</summary>
    private static async Task<string?> RunPackageAsync(string id, string verb, OutputLog? log = null)
    {
        if (id == OfficeId) return verb == "upgrade" ? await OfficeUpdate.RunAsync(line => log?.Line(line)) : "Office kann Bastion nur aktualisieren.";
        var (cmd, error) = await CommandAsync(id, verb, null, false);
        if (cmd is null) return error;
        var output = "";
        async Task<int> Run(PackageCommand command, bool asUser)
        {
            log?.Line($"[start] {command.Display}{(asUser ? " runAs=Benutzer" : "")}");
            int code;
            if (asUser && OperatingSystem.IsWindows())
            {
                var user = log ?? new OutputLog();
                code = await InstallJobs.RunAsUserAsync(user, command);
                output = user.ToString();
            }
            else (code, output) = await RunAsync(command.File, command.Args, TimeSpan.FromMinutes(30), command.Env, log);
            log?.Line($"[ende] Exit-Code {code}");
            return code;
        }
        if (verb == "upgrade" && cmd.Tool == "winget") return (await UpgradeWingetAsync(id, cmd, false, Run, line => log?.Line(line))).Error;
        var exit = await Run(cmd, false);
        return Failure(cmd, exit, LastLine(output));
    }

    /// <summary>Fehlermeldung zu einem Exit-Code, null = in Ordnung.</summary>
    internal static string? Failure(PackageCommand cmd, int code, string lastLine)
        => cmd.IsOk(code) ? null : (cmd.Tool == "winget" ? WingetUpgrade.Explain(code) : null) ?? $"{cmd.Tool} meldet {code}: {lastLine}";

    /// <summary>Aktualisiert mit winget und merkt sich, wenn es dafür auf keinem Weg ein Update gibt.</summary>
    internal static async Task<WingetUpgrade.Result> UpgradeWingetAsync(string id, PackageCommand cmd, bool asUser, Func<PackageCommand, bool, Task<int>> run, Action<string> note)
    {
        var result = await WingetUpgrade.RunAsync(cmd, asUser, run, note);
        // Eine von Hand gewählte Version sagt nichts darüber, ob sich das Programm sonst aktualisieren lässt.
        if (result.Elsewhere && !cmd.Args.Contains("--version")) Notes.Add(id[(id.IndexOf(':') + 1)..]);
        return result;
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.+:~_-]{0,63}$")] private static partial Regex VersionPattern();

    public static bool ValidVersion(string? v) => string.IsNullOrEmpty(v) || VersionPattern().IsMatch(v);

    /// <summary>
    /// Befehl für install, upgrade oder uninstall. version = bestimmte Version (sonst die neueste),
    /// user = winget als angemeldeter Benutzer (Benutzerinstallation) statt maschinenweit.
    /// </summary>
    public static async Task<(PackageCommand? Command, string? Error)> CommandAsync(string id, string verb, string? version, bool user, string? extra = null)
    {
        var (manager, package) = id.Split(':', 2) is [var m, var p] ? (m, p) : ("", "");
        if (!ValidVersion(version)) return (null, "Ungültige Version.");
        if (SplitArguments(extra) is not { } more) return (null, "Die weiteren Parameter enthalten unerlaubte Zeichen oder ein offenes Anführungszeichen.");
        if (more.Length > 0 && (verb != "install" || manager is not ("winget" or "choco"))) return (null, "Weitere Parameter gibt es nur beim Installieren mit winget und Chocolatey.");
        if (UnixPackages.Names.Contains(manager)) return await UnixPackages.CommandAsync(manager, package, verb, version);
        if (!PackageId().IsMatch(package)) return (null, "Ungültige Kennung.");
        var ver = string.IsNullOrEmpty(version) || verb == "uninstall" ? [] : new[] { "--version", version };
        if (manager == "winget")
        {
            if (WingetPath() is not { } winget) return (null, "winget ist nicht installiert.");
            string[] args = verb == "uninstall"
                ? ["uninstall", "--id", package, "--exact", "--silent", "--accept-source-agreements", "--disable-interactivity"]
                : WingetInstall(verb, package, ver, user, more);
            // 0 = ok; 0x8A150109/0x8A15010B = fertig nach einem Neustart; 0x8A15002B beim Installieren = schon auf dem neuesten Stand.
            return (new PackageCommand(user ? "winget" : winget, args, "winget",
                c => c is 0 or unchecked((int)0x8A150109) or unchecked((int)0x8A15010B) || verb == "install" && c == WingetUpgrade.NotApplicable), null);
        }
        if (manager == "choco")
        {
            if (ChocoPath() is not { } choco) return (null, "Chocolatey ist nicht installiert.");
            return (new PackageCommand(choco, ChocoInstall(verb, package, ver, more), "choco", c => c is 0 or 1641 or 3010), null);
        }
        return (null, "Unbekannte Quelle.");
    }

    // Diese Parameter stehen auch als Hinweis im Dialog „Software installieren“ (apps.js, Always). Doppelt lehnt winget sie ab.
    private static readonly string[] WingetAlways = ["--silent", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"], ChocoAlways = ["-y", "--no-progress"];

    internal static string[] WingetInstall(string verb, string package, string[] version, bool user, string[] extra)
    {
        string[] scope = extra.Any(a => a == "--scope" || a.StartsWith("--scope=", StringComparison.Ordinal)) ? [] : ["--scope", user ? "user" : "machine"];
        return [verb, "--id", package, "--exact", .. version, .. WingetAlways, .. scope, .. extra.Where(a => a is not "-h" && !WingetAlways.Contains(a))];
    }

    internal static string[] ChocoInstall(string verb, string package, string[] version, string[] extra)
        => [verb, package, .. version, .. ChocoAlways, .. extra.Where(a => a is not ("--yes" or "--confirm") && !ChocoAlways.Contains(a))];

    /// <summary>Teilt an Leerzeichen, "…" hält zusammen. null bei Zeichen, die cmd auswertet (winget läuft beim Benutzer über cmd), oder offenem Anführungszeichen.</summary>
    internal static string[]? SplitArguments(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        if (text.Any(c => char.IsControl(c) || "&|<>^%!".Contains(c))) return null;
        var list = new List<string>();
        var current = new StringBuilder();
        bool quoted = false, any = false;
        foreach (var c in text)
        {
            if (c == '"') { quoted = !quoted; any = true; }
            else if (c == ' ' && !quoted) { if (any) list.Add(current.ToString()); current.Clear(); any = false; }
            else { current.Append(c); any = true; }
        }
        if (any) list.Add(current.ToString());
        return quoted ? null : [.. list];
    }

    /// <summary>Verfügbare Versionen (neueste zuerst, höchstens 50).</summary>
    public static async Task<AgentActionResult> VersionsAsync(IReadOnlyDictionary<string, string> args)
    {
        var manager = args.GetValueOrDefault("manager") ?? "";
        var id = args.GetValueOrDefault("id") ?? "";
        if (!ValidId($"{manager}:{id}")) return new AgentActionResult(false, "Ungültige Kennung.");
        List<string> list = [];
        if (manager == "winget" && WingetPath() is { } winget)
        {
            var (_, output) = await RunAsync(winget, ["show", "--id", id, "--exact", "--versions", "--accept-source-agreements", "--disable-interactivity"], TimeSpan.FromSeconds(38));
            list = ParseWingetVersions(output);
        }
        else if (manager == "choco" && ChocoPath() is { } choco)
        {
            var (_, output) = await RunAsync(choco, ["search", id, "--exact", "--all-versions", "-r"], TimeSpan.FromSeconds(38));
            list = output.Replace("\r", "").Split('\n').Select(l => l.Split('|')).Where(f => f.Length >= 2 && f[0].Equals(id, StringComparison.OrdinalIgnoreCase) && VersionPattern().IsMatch(f[1]))
                .Select(f => f[1]).ToList();
        }
        else if (UnixPackages.Names.Contains(manager)) list = await UnixPackages.VersionsAsync(manager, id);
        list = list.Distinct().Take(50).ToList();
        return new AgentActionResult(true, $"{list.Count} Versionen", System.Text.Json.JsonSerializer.Serialize(list));
    }

    /// <summary>„winget show --versions“: Kopf, Strichlinie, dann eine Version pro Zeile.</summary>
    internal static List<string> ParseWingetVersions(string output)
    {
        var lines = output.Replace("\r", "").Split('\n').Select(l => l.Contains('\b') ? l[(l.LastIndexOf('\b') + 1)..] : l).Select(l => l.Trim()).ToList();
        var dash = lines.FindIndex(l => l.Length > 3 && l.All(c => c == '-'));
        return dash < 0 ? [] : lines.Skip(dash + 1).Where(l => VersionPattern().IsMatch(l)).ToList();
    }

    private static string LastLine(string s) => s.Replace("\r", "").Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";

    private static async Task<(int Code, string Output)> RunAsync(string file, string[] args, TimeSpan timeout, IReadOnlyDictionary<string, string>? env = null, OutputLog? log = null)
    {
        try
        {
            var psi = new ProcessStartInfo(file)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            foreach (var (k, v) in env ?? new Dictionary<string, string>()) psi.Environment[k] = v;
            if (log is not null) return await log.RunAsync(psi, timeout);
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(timeout);
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch (InvalidOperationException) { } return (-1, "Zeitüberschreitung"); }
            return (p.ExitCode, await stdout + await stderr);
        }
        catch (System.ComponentModel.Win32Exception ex) { return (-1, ex.Message); }
    }
}
