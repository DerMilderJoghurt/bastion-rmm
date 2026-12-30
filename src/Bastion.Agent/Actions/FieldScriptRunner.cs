using System.Diagnostics;
using System.Text;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Führt die Skripte aus, die eigene Felder füllen (ab 0.76.0), als SYSTEM bzw. root und höchstens <see cref="FieldScriptResultDto.Limit"/>
/// lang. Ihr Text kommt über eine Umgebungsvariable, die das Skript selbst nicht mehr sieht, und steht nie im Log.
/// </summary>
public sealed class FieldScriptRunner(ILogger<FieldScriptRunner> logger)
{
    private const string Variable = "BASTION_FIELD_SCRIPT";
    private readonly SemaphoreSlim _one = new(1);

    /// <summary>Meldet die Ergebnisse über die offene Verbindung.</summary>
    public Func<Guid, IReadOnlyList<FieldScriptResultDto>, Task>? Finished { get; set; }

    /// <summary>Kehrt sofort zurück, damit andere Aufträge nicht warten.</summary>
    public void Start(Guid run, IReadOnlyList<FieldScriptDto> scripts, CancellationToken ct) => _ = Task.Run(async () =>
    {
        try
        {
            await _one.WaitAsync(ct);
            var results = new List<FieldScriptResultDto>();
            try { foreach (var script in scripts) results.Add(await RunAsync(script, FieldScriptResultDto.Limit, ct)); }
            finally { _one.Release(); }
            logger.LogDebug("{Count} Skripte für eigene Felder gelaufen, {Failed} mit Fehler", results.Count, results.Count(r => r.Error is not null));
            if (Finished is { } finished) await finished(run, results);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { logger.LogWarning("Skripte für eigene Felder nicht gemeldet: {Message}", ex.Message); }
    }, ct);

    internal static async Task<FieldScriptResultDto> RunAsync(FieldScriptDto script, TimeSpan limit, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        FieldScriptResultDto Result(string output, string? error) => new(script.Field, output, error, (int)clock.ElapsedMilliseconds);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limit);
        Process? process = null;
        try
        {
            process = VerboseLog.Start(Command(script.Script)) ?? throw new InvalidOperationException("Das Skript ließ sich nicht starten.");
            process.StandardInput.Close();
            var output = ReadAsync(process.StandardOutput, FieldScriptResultDto.MaxOutput, timeout.Token);
            var error = ReadAsync(process.StandardError, 4000, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            var (text, problem) = (await output, await error);
            if (process.ExitCode == 0) return Result(text, null);
            var why = PowerShellRunner.CleanError(problem);
            return Result(text, why.Length > 0 ? why : $"Das Skript endete mit Code {process.ExitCode}.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { process?.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
            return Result("", $"Das Skript lief länger als {limit.TotalSeconds:0} Sekunden und wurde beendet.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return Result("", ex.Message); }
        finally { process?.Dispose(); }
    }

    private static ProcessStartInfo Command(string script)
    {
        var windows = OperatingSystem.IsWindows();
        var psi = new ProcessStartInfo(windows ? Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe") : "/bin/sh")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = ConsoleText.Encoding, StandardErrorEncoding = ConsoleText.Encoding, WorkingDirectory = windows ? Environment.SystemDirectory : "/",
        };
        psi.Environment[Variable] = script.ReplaceLineEndings("\n");
        if (windows)
        {
            const string start = $"$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; {ConsoleText.PowerShellOutput}\n$s=[scriptblock]::Create($env:{Variable}); Remove-Item env:{Variable}\n. $s";
            foreach (var a in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(start)) }) psi.ArgumentList.Add(a);
        }
        else
        {
            // Der Dienst startet mit einem kurzen Suchpfad, auf dem Mac ohne Homebrew.
            psi.Environment["PATH"] = "/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin:/opt/homebrew/bin";
            foreach (var a in new[] { "-c", $"s=${Variable}; unset {Variable}; eval \"$s\"" }) psi.ArgumentList.Add(a);
        }
        return psi;
    }

    /// <summary>Liest bis zum Ende, merkt sich aber nur den Anfang. Sonst füllte ein Skript in einer Schleife den Speicher.</summary>
    private static async Task<string> ReadAsync(StreamReader reader, int max, CancellationToken ct)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer, ct)) > 0)
            if (text.Length < max) text.Append(buffer, 0, Math.Min(read, max - text.Length));
        var said = text.Replace("\0", "").ToString().Trim();
        return OperatingSystem.IsWindows() ? ConsoleText.Repair(said) : said;
    }
}
