using System.Diagnostics;
using System.Text;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Führt die Skripte der KI-Befehle aus (ab 0.93.0), als SYSTEM bzw. root und mit einer Höchstdauer. Der Auftrag ist sofort beantwortet, die Ausgabe folgt
/// über <see cref="IAgentHubServer.ReportScript"/>, notfalls erst nach dem nächsten Verbinden. Der Text eines Skripts steht nie im Log.
/// </summary>
public sealed class ScriptRunner(ILogger<ScriptRunner> logger)
{
    private const string Variable = "BASTION_SCRIPT";
    private const int MaxWaiting = 200;
    private readonly SemaphoreSlim _parallel = new(4), _sending = new(1);
    private readonly Queue<ScriptResultDto> _finished = [];
    private Func<ScriptResultDto, Task>? _report;

    public AgentActionResult Action(IReadOnlyDictionary<string, string> args)
    {
        if (!Guid.TryParse(args.GetValueOrDefault("id"), out var id) || args.GetValueOrDefault("script") is not { Length: > 0 } script) return new(false, "Der Auftrag ist unvollständig.");
        if (script.Length > ScriptResultDto.MaxScript) return new(false, "Das Skript ist zu lang.");
        var shell = args.GetValueOrDefault("shell") ?? "";
        if (OperatingSystem.IsWindows() ? shell is not (ScriptShells.PowerShell or ScriptShells.Cmd) : shell != ScriptShells.Bash) return new(false, "Dieses Skript passt nicht zum Betriebssystem des Geräts.");
        var limit = TimeSpan.FromSeconds(int.TryParse(args.GetValueOrDefault("limit"), out var s) ? Math.Clamp(s, 1, ScriptResultDto.MaxSeconds) : ScriptResultDto.DefaultSeconds);
        _ = Task.Run(async () =>
        {
            await _parallel.WaitAsync();
            ScriptResultDto result;
            try { result = await RunAsync(id, shell, script, limit); }
            finally { _parallel.Release(); }
            logger.LogInformation("Skript {Id}: {State}", id, result.Problem ?? $"Code {result.ExitCode} nach {Spoken.Time(TimeSpan.FromMilliseconds(result.Milliseconds))}");
            lock (_finished)
            {
                _finished.Enqueue(result);
                while (_finished.Count > MaxWaiting) _finished.Dequeue();
            }
            await SendAsync();
        });
        return new(true, "Das Skript läuft.", AgentActions.JobPrefix + id);
    }

    /// <summary>Ab jetzt steht eine Verbindung. Was ohne sie fertig wurde, geht gleich hinaus.</summary>
    public void Connected(Func<ScriptResultDto, Task> report)
    {
        Volatile.Write(ref _report, report);
        _ = SendAsync();
    }

    private async Task SendAsync()
    {
        await _sending.WaitAsync();
        try
        {
            while (Volatile.Read(ref _report) is { } report)
            {
                ScriptResultDto? next;
                lock (_finished) if (!_finished.TryPeek(out next)) return;
                try { await report(next); }
                catch (Microsoft.AspNetCore.SignalR.HubException ex) { logger.LogWarning("Ausgabe des Skripts {Id} nicht angenommen: {Message}", next.Id, ex.Message); }
                catch (Exception ex) { logger.LogDebug("Ausgabe des Skripts {Id} folgt nach dem nächsten Verbinden: {Message}", next.Id, ex.Message); return; }
                lock (_finished) if (_finished.TryPeek(out var first) && ReferenceEquals(first, next)) _finished.Dequeue();
            }
        }
        finally { _sending.Release(); }
    }

    internal static async Task<ScriptResultDto> RunAsync(Guid id, string shell, string script, TimeSpan limit)
    {
        var clock = Stopwatch.StartNew();
        var (output, errors) = (new Head(ScriptResultDto.MaxOutput), new Head(ScriptResultDto.MaxErrors));
        ScriptResultDto Result(int? code, string? problem, bool late = false)
        {
            var text = errors.Text;
            if (text.StartsWith("#< CLIXML", StringComparison.Ordinal)) text = PowerShellRunner.ErrorText(text);
            return new(id, code, output.Text, text, problem, clock.ElapsedMilliseconds, late, output.Cut || errors.Cut);
        }
        string? file = null;
        Process? process = null;
        try
        {
            if (shell == ScriptShells.Cmd) file = WriteBatch(id, script);
            process = VerboseLog.Start(Command(shell, script, file)) ?? throw new InvalidOperationException("Das Skript ließ sich nicht starten.");
            process.StandardInput.Close();
            using var timeout = new CancellationTokenSource(limit);
            var reading = Task.WhenAll(output.ReadAsync(process.StandardOutput), errors.ReadAsync(process.StandardError));
            try { await process.WaitForExitAsync(timeout.Token).WaitAsync(timeout.Token); }
            catch (OperationCanceledException) when (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
                await Task.WhenAny(reading, Task.Delay(2000));
                return Result(null, $"Das Skript lief länger als {limit.TotalSeconds:0} Sekunden und wurde beendet.", late: true);
            }
            catch (OperationCanceledException) { }
            var code = process.ExitCode;
            // Lässt ein Skript etwas im Hintergrund laufen, hält das die Ausgabe offen.
            await Task.WhenAny(reading, Task.Delay(2000));
            return Result(code, null);
        }
        catch (Exception ex) { return Result(null, ex.Message); }
        finally
        {
            process?.Dispose();
            if (file is not null) try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>cmd kennt mehrere Zeilen nur aus einer Datei. Der Ordner gehört SYSTEM und den Administratoren, die Datei ist danach wieder weg.</summary>
    private static string WriteBatch(Guid id, string script)
    {
        var folder = Path.Combine(AgentPaths.DefaultDataDirectory(), "scripts");
        Directory.CreateDirectory(folder);
        foreach (var old in new DirectoryInfo(folder).EnumerateFiles("*.cmd").Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)))
            try { old.Delete(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var file = Path.Combine(folder, $"{id:N}.cmd");
        File.WriteAllText(file, Batch(script), new UTF8Encoding(false));
        return file;
    }

    internal static string Batch(string script) => "@echo off\r\n@chcp 65001>nul\r\n" + script.ReplaceLineEndings("\r\n") + "\r\n";

    private static ProcessStartInfo Command(string shell, string script, string? file)
    {
        var windows = OperatingSystem.IsWindows();
        var psi = new ProcessStartInfo(shell switch
        {
            ScriptShells.PowerShell => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            ScriptShells.Cmd => Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            _ => File.Exists("/bin/bash") ? "/bin/bash" : "/bin/sh",
        })
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = windows ? Environment.SystemDirectory : "/",
        };
        string[] arguments;
        if (shell == ScriptShells.Cmd) arguments = ["/d", "/c", file!];
        else
        {
            psi.Environment[Variable] = script.ReplaceLineEndings("\n");
            arguments = windows
                ? ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-OutputFormat", "Text", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(PowerShellStart))]
                : ["-c", $"s=${Variable}; unset {Variable}; eval \"$s\""];
            // Der Dienst startet mit einem kurzen Suchpfad, auf dem Mac ohne Homebrew.
            if (!windows) psi.Environment["PATH"] = "/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin:/opt/homebrew/bin";
        }
        foreach (var a in arguments) psi.ArgumentList.Add(a);
        return psi;
    }

    /// <summary>Ein breites Fenster, sonst kürzt PowerShell Tabellen auf 80 Zeichen. Am Ende zählt der Code des letzten Programms.</summary>
    private const string PowerShellStart = $$"""
        $ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.Encoding]::UTF8
        try { $b=$Host.UI.RawUI.BufferSize; $b.Width=240; $Host.UI.RawUI.BufferSize=$b } catch { }
        Remove-Variable b -ErrorAction SilentlyContinue; $global:LASTEXITCODE=0
        $s=[scriptblock]::Create($env:{{Variable}}); Remove-Item env:{{Variable}}
        . $s
        exit $LASTEXITCODE
        """;

    /// <summary>Liest bis zum Ende, merkt sich aber nur den Anfang. Sonst füllte ein Skript in einer Schleife den Speicher.</summary>
    private sealed class Head(int max)
    {
        private readonly StringBuilder _text = new();
        public bool Cut { get; private set; }
        public string Text { get { lock (_text) return _text.ToString().Trim('\r', '\n', ' ', '\uFEFF'); } }

        public async Task ReadAsync(StreamReader reader)
        {
            var buffer = new char[4096];
            int read;
            try
            {
                while ((read = await reader.ReadAsync(buffer)) > 0)
                    lock (_text)
                    {
                        var part = new string(buffer, 0, read).Replace("\0", "");
                        if (part.Length > max - _text.Length) (part, Cut) = (part[..(max - _text.Length)], true);
                        _text.Append(part);
                    }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        }
    }
}
