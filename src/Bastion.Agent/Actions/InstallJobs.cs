using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Bastion.Agent.Channels;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Installationen aus dem Dialog „Software installieren“ (ab 0.23.0): Warteschlange, eine nach der anderen
/// (winget, msiexec und Paketverwaltungen vertragen keine parallelen Läufe), mit mitgeschriebener Konsolenausgabe.
/// </summary>
public sealed partial class InstallJobs(ILogger logger)
{
    private const int MaxJobs = 8;
    private const int MaxOutput = 12_000;

    private sealed class Job
    {
        public required string Id, Op, Name, Package, Manager, RunAs;
        public string? Version, Extra;
        public string Status = "queued";
        public readonly OutputLog Output = new(MaxOutput);
        public DateTimeOffset StartedUtc = DateTimeOffset.UtcNow;
        public DateTimeOffset? FinishedUtc;
        public int? ExitCode;
        public string? Message;
        /// <summary>Protokoll des Installationsprogramms, wenn es eins gibt.</summary>
        public string? Log;
    }

    private readonly object _gate = new();
    private readonly List<Job> _jobs = [];
    private readonly SemaphoreSlim _queue = new(1, 1);

    /// <summary>Wird nach jedem Auftrag aufgerufen (Updates neu einlesen).</summary>
    public Func<Task>? Finished { get; set; }

    /// <summary>Meldet das Ergebnis jedes Auftrags (Id, Erfolg, Fehlertext).</summary>
    public Action<string, bool, string?>? Completed { get; set; }

    /// <summary>Meldet jede fertige Aktualisierung (Paket, Name, Fehlertext oder null).</summary>
    public Action<string, string, string?>? Upgraded { get; set; }

    public bool Busy { get { lock (_gate) return _jobs.Any(j => j.Status is "queued" or "running"); } }

    public List<InstallJobDto> Snapshot()
    {
        lock (_gate)
            return _jobs.Select(j => new InstallJobDto(j.Id, j.Op, j.Name, j.Package, j.Manager, j.Version, j.RunAs, j.Status,
                j.Output.ToString(), j.StartedUtc, j.FinishedUtc, j.ExitCode, j.Message)).ToList();
    }

    public bool Dismiss(string id)
    {
        lock (_gate) return _jobs.RemoveAll(j => j.Id == id && j.Status is "ok" or "failed") > 0;
    }

    /// <summary>op = appinstall, appupgrade oder appuninstall; package = "manager:id".</summary>
    public string Enqueue(string op, string package, string name, string? version, bool asUser, string? extra = null)
    {
        var (manager, id) = package.Split(':', 2) is [var m, var p] ? (m, p) : ("", package);
        var job = new Job
        {
            Id = Guid.NewGuid().ToString("N")[..12], Op = op, Name = name.Length > 0 ? name : id, Package = id, Manager = manager,
            Version = string.IsNullOrEmpty(version) ? null : version, RunAs = asUser ? "user" : "system", Extra = extra,
        };
        lock (_gate)
        {
            _jobs.Insert(0, job);
            // Alte abgeschlossene Einträge fallen weg.
            while (_jobs.Count > MaxJobs && _jobs.FindLastIndex(j => j.Status is "ok" or "failed") is var last and >= 0) _jobs.RemoveAt(last);
        }
        _ = Task.Run(() => RunAsync(job, package));
        return job.Id;
    }

    private static void Append(Job job, string text) => job.Output.Add(text);

    private async Task RunAsync(Job job, string package)
    {
        await _queue.WaitAsync();
        try
        {
            lock (_gate) { job.Status = "running"; job.StartedUtc = DateTimeOffset.UtcNow; }
            var verb = job.Op switch { "appupgrade" => "upgrade", "appuninstall" => "uninstall", _ => "install" };
            if (package == AppManagers.OfficeId)
            {
                var problem = verb == "upgrade" ? await OfficeUpdate.RunAsync(job.Output.Line) : "Office kann Bastion nur aktualisieren.";
                Done(job, problem is null, null, problem);
                return;
            }
            var (cmd, error) = await AppManagers.CommandAsync(package, verb, job.Version, job.RunAs == "user", job.Extra);
            if (cmd is null) { Done(job, false, null, error); return; }
            async Task<int> Run(PackageCommand command, bool asUser)
            {
                job.Output.Line($"[start] {command.Display} runAs={(asUser ? "Benutzer" : "System")}");
                var (logged, file) = InstallerLog.For(command, asUser);
                int exit;
                try { exit = asUser && OperatingSystem.IsWindows() ? await RunAsUserAsync(job.Output, command) : await RunProcessAsync(job, logged); }
                finally { job.Log = InstallerLog.Take(file) ?? job.Log; }
                job.Output.Line($"[ende] Exit-Code {exit}");
                return exit;
            }
            if (verb == "upgrade" && cmd.Tool == "winget")
            {
                var result = await AppManagers.UpgradeWingetAsync(package, cmd, job.RunAs == "user", Run, job.Output.Line);
                Done(job, result.Error is null, result.Code, result.Error);
                return;
            }
            var code = await Run(cmd, job.RunAs == "user");
            var failure = AppManagers.Failure(cmd, code, LastLine(job), job.Output.ToString());
            Done(job, failure is null, code, failure);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Installation {Package} fehlgeschlagen", package);
            Done(job, false, null, ex.Message);
        }
        finally
        {
            _queue.Release();
            if (Finished is { } f) { try { await f(); } catch (Exception ex) { logger.LogDebug("Nachlauf: {Message}", ex.Message); } }
        }
    }

    private void Done(Job job, bool ok, int? code, string? message)
    {
        lock (_gate) { job.Status = ok ? "ok" : "failed"; job.ExitCode = code; job.Message = message; job.FinishedUtc = DateTimeOffset.UtcNow; }
        if (message is not null) Append(job, $"[fehler] {message}\n");
        InstallReports.Add(job.Op switch { "appupgrade" => InstallActions.Upgrade, "appuninstall" => InstallActions.Uninstall, _ => InstallActions.Install }, $"{job.Manager}:{job.Package}", job.Name, job.Manager,
            ok ? null : message ?? "", code, job.Output.ToString(), job.Log, job.Version, job.Id, job.RunAs == "user", !string.IsNullOrWhiteSpace(job.Extra));
        job.Log = null;
        if (job.Op == "appupgrade") Upgraded?.Invoke($"{job.Manager}:{job.Package}", job.Name, ok ? null : message ?? "Die Aktualisierung ist fehlgeschlagen.");
        Completed?.Invoke(job.Id, ok, message);
    }

    private string LastLine(Job job)
    {
        lock (_gate)
            return job.Output.ToString().Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && !l.StartsWith("[ende]", StringComparison.Ordinal)) ?? "";
    }

    private async Task<int> RunProcessAsync(Job job, PackageCommand cmd)
    {
        var psi = new ProcessStartInfo(cmd.File)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = OperatingSystem.IsWindows() ? Environment.SystemDirectory : "/tmp",
        };
        foreach (var a in cmd.Args) psi.ArgumentList.Add(a);
        if (!OperatingSystem.IsWindows()) { psi.Environment["LC_ALL"] = "C"; psi.Environment["LANG"] = "C"; }
        foreach (var (k, v) in cmd.Env ?? new Dictionary<string, string>()) psi.Environment[k] = v;
        using var p = VerboseLog.Start(psi)!;
        p.StandardInput.Close();
        var outTask = PumpAsync(job, p.StandardOutput);
        var errTask = PumpAsync(job, p.StandardError);
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(60));
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch (InvalidOperationException) { } Append(job, "[fehler] Zeitüberschreitung nach 60 Minuten\n"); return -1; }
        await Task.WhenAll(outTask, errTask);
        return p.ExitCode;
    }

    private static async Task PumpAsync(Job job, StreamReader reader)
    {
        var buffer = new char[4096];
        int n;
        while ((n = await reader.ReadAsync(buffer)) > 0) Append(job, new string(buffer, 0, n));
    }

    /// <summary>winget als angemeldeter Benutzer in dessen Sitzung (Pseudo-Konsole, Ausgabe ohne Steuerzeichen).</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static async Task<int> RunAsUserAsync(OutputLog output, PackageCommand cmd)
    {
        var session = Remote.Windows.Native.WTSGetActiveConsoleSessionId();
        if (session == Remote.Windows.Native.NoConsoleSession) throw new InvalidOperationException("Es ist niemand am Bildschirm angemeldet.");
        var cmdExe = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        using var term = TerminalFactory.Start(cmdExe, ["/c", cmd.Tool, .. cmd.Args], Environment.SystemDirectory, 160, 40, session);
        var buffer = new byte[8192];
        var pump = Task.Run(async () =>
        {
            try { int n; while ((n = await term.Output.ReadAsync(buffer)) > 0) output.Add(Encoding.UTF8.GetString(buffer, 0, n)); }
            catch (IOException) { }
        });
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(60));
        var code = await term.WaitForExitAsync(cts.Token);
        await Task.WhenAny(pump, Task.Delay(2000));
        return code;
    }

    [GeneratedRegex(@"\x1B\[[0-9;?]*[ -/]*[@-~]|\x1B\][^\x07]*\x07|\x1B[()][A-Z0-9]|[\x00-\x08\x0B\x0C\x0E-\x1F]")] private static partial Regex Control();

    /// <summary>Farben, Cursorbewegungen und andere Steuerzeichen entfernen; Zeilenende und Wagenrücklauf bleiben.</summary>
    internal static string StripControl(string text) => Control().Replace(text.Replace("\b", ""), "");

    internal static bool IsSpinner(string line)
    {
        var t = line.Trim();
        return t.Length > 0 && t.Length <= 2 && t.All(c => c is '-' or '\\' or '|' or '/');
    }
}
