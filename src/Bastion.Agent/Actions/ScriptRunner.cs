using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Führt die Skripte der KI-Befehle aus (ab 0.93.0), als SYSTEM bzw. root und mit einer Höchstdauer. Der Auftrag ist sofort beantwortet, die Ausgabe folgt
/// über <see cref="IAgentHubServer.ReportScript"/>, notfalls erst nach dem nächsten Verbinden. Der Text eines Skripts steht nie im Log.
/// Skripte aus der Bibliothek (ab 0.106.0) bringen dazu ihre Eingaben mit, wählen die PowerShell und laufen auf Wunsch als angemeldeter Benutzer.
/// </summary>
public sealed class ScriptRunner(ILogger<ScriptRunner> logger)
{
    private const string Variable = "BASTION_SCRIPT", ValuesVariable = "BASTION_VALUES";
    private const int MaxWaiting = 200;
    private readonly SemaphoreSlim _parallel = new(4), _sending = new(1);
    private readonly Queue<ScriptResultDto> _finished = [];
    private Func<ScriptResultDto, Task>? _report;

    public AgentActionResult Action(IReadOnlyDictionary<string, string> args)
    {
        if (!Guid.TryParse(args.GetValueOrDefault("id"), out var id) || args.GetValueOrDefault("script") is not { Length: > 0 } script) return new(false, "Der Auftrag ist unvollständig.");
        var setup = ScriptSetupDto.Parse(args.GetValueOrDefault(ScriptSetupDto.Key));
        if (setup is null && args.ContainsKey(ScriptSetupDto.Key)) return new(false, "Der Auftrag ist unvollständig.");
        if (script.Length > (setup is null ? ScriptResultDto.MaxScript : ScriptSetupDto.MaxScript)) return new(false, "Das Skript ist zu lang.");
        if (setup?.Values?.FirstOrDefault(v => !ScriptNames.Valid(v.Name)) is { } wrong) return new(false, $"Die Eingabe „{wrong.Name}“ hat einen Namen, der nicht geht.");
        var shell = args.GetValueOrDefault("shell") ?? "";
        if (OperatingSystem.IsWindows() ? shell is not (ScriptShells.PowerShell or ScriptShells.Cmd) : shell != ScriptShells.Bash && !(shell == ScriptShells.PowerShell && setup?.Edition == ScriptSetupDto.Seven))
            return new(false, "Dieses Skript passt nicht zum Betriebssystem des Geräts.");
        var limit = TimeSpan.FromSeconds(int.TryParse(args.GetValueOrDefault("limit"), out var s) ? Math.Clamp(s, 1, ScriptResultDto.MaxSeconds) : ScriptResultDto.DefaultSeconds);
        _ = Task.Run(async () =>
        {
            await _parallel.WaitAsync();
            ScriptResultDto result;
            try { result = await RunAsync(id, shell, script, limit, setup); }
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

    internal static async Task<ScriptResultDto> RunAsync(Guid id, string shell, string script, TimeSpan limit, ScriptSetupDto? setup = null)
    {
        var secrets = ScriptMask.Secrets(setup);
        var clock = Stopwatch.StartNew();
        var (output, errors) = (new Head(ScriptResultDto.MaxOutput), new Head(ScriptResultDto.MaxErrors));
        string? file = null, program = null;
        // Zwischen diesen Marken stehen am Ende die Variablen.
        var mark = setup?.Wants == true && shell != ScriptShells.Bash ? $"#bastion-{Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16))}#" : null;
        ScriptResultDto Result(int? code, string? problem, bool late = false)
        {
            var before = mark is null || shell != ScriptShells.Cmd ? null : ScriptVariables.Environment(output.Take(ScriptVariables.Before(mark)));
            var found = mark is null ? null : output.Take(mark);
            var (said, text) = (output.Text, errors.Text);
            if (OperatingSystem.IsWindows() && shell == ScriptShells.PowerShell) (said, text) = (ConsoleText.Repair(said), ConsoleText.Repair(text));
            if (text.StartsWith("#< CLIXML", StringComparison.Ordinal)) text = PowerShellRunner.ErrorText(text);
            return new(id, code, ScriptMask.Apply(said, secrets), ScriptMask.Apply(text, secrets), problem is null ? null : ScriptMask.Apply(problem, secrets), clock.ElapsedMilliseconds, late, output.Cut || errors.Cut, program, found is null ? null : ScriptVariables.Read(found, setup!, before));
        }
        Process? process = null;
        IDisposable? own = null;
        try
        {
            if (shell == ScriptShells.PowerShell) { if (Missing(setup, out program) is { } missing) return Result(null, missing); }
            else program = shell == ScriptShells.Cmd ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : File.Exists("/bin/bash") ? "/bin/bash" : "/bin/sh";
            if (shell == ScriptShells.Cmd) file = WriteBatch(id, mark is null ? Batch(script) : ScriptVariables.Batch(script, mark));
            var command = Command(shell, program!, script, file, setup, mark);
            StreamReader heard, wrong;
            if (setup?.User == true)
            {
                if (!OperatingSystem.IsWindows()) return Result(null, "Als angemeldeter Benutzer läuft ein Skript mit diesem Agent nur unter Windows.");
                if (InstallJobs.SessionFor(null) is not { } session) return Result(null, "Niemand ist angemeldet. Das Skript soll als angemeldeter Benutzer laufen.");
                var started = UserScriptProcess.Start(command, session, file);
                (own, process, heard, wrong) = (started, started.Process, started.Output, started.Errors);
            }
            else
            {
                process = VerboseLog.Start(command) ?? throw new InvalidOperationException("Das Skript ließ sich nicht starten.");
                process.StandardInput.Close();
                (heard, wrong) = (process.StandardOutput, process.StandardError);
            }
            using var timeout = new CancellationTokenSource(limit);
            var reading = Task.WhenAll(output.ReadAsync(heard), errors.ReadAsync(wrong));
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
            own?.Dispose();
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
        File.WriteAllText(file, script, new UTF8Encoding(false));
        return file;
    }

    internal static string Batch(string script) => "@echo off\r\n@chcp 65001>nul\r\n" + script.ReplaceLineEndings("\r\n") + "\r\n";

    /// <summary>Sucht genau die PowerShell, die das Skript verlangt. Fehlt sie, startet nie still eine andere.</summary>
    /// <returns>null = gefunden, sonst was fehlt und was hilft.</returns>
    internal static string? Missing(ScriptSetupDto? setup, out string? program)
    {
        var (seven, narrow) = (setup?.Edition == ScriptSetupDto.Seven, setup?.Bits == 32);
        program = null;
        if (!OperatingSystem.IsWindows())
        {
            if (!seven || narrow) return "Diese PowerShell gibt es nur unter Windows. Stell das Skript auf PowerShell 7 in 64 Bit um.";
            return (program = Channels.ShellChannel.FindSystemPwsh()) is not null ? null : "PowerShell 7 ist auf diesem Gerät nicht installiert. Installiere sie dort (Paket „powershell“) und starte das Skript noch einmal.";
        }
        if (setup is null)
        {
            program = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            return null;
        }
        if (!narrow && !Environment.Is64BitOperatingSystem) return "Dieses Windows ist eine 32-Bit-Version. Stell das Skript auf 32 Bit um.";
        if (!seven)
        {
            // Ein 32-Bit-Programm sieht unter „System32“ die 32-Bit-Fassung, die andere erreicht es nur über „Sysnative“.
            var folder = !Environment.Is64BitOperatingSystem ? Environment.SystemDirectory
                : narrow ? Environment.GetFolderPath(Environment.SpecialFolder.SystemX86)
                : Environment.Is64BitProcess ? Environment.SystemDirectory : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Sysnative");
            program = Path.Combine(folder, "WindowsPowerShell", "v1.0", "powershell.exe");
            if (File.Exists(program)) return null;
            program = null;
            return $"Windows PowerShell 5.1 ({(narrow ? "32" : "64")} Bit) fehlt auf diesem Gerät. {(narrow ? "Stell das Skript auf 64 Bit um. Auf Windows Server ohne Oberfläche gibt es 32 Bit nur mit dem Feature „WoW64-Unterstützung“." : "Prüfe unter „Windows-Features“, ob PowerShell eingeschaltet ist.")}";
        }
        var programs = Environment.GetEnvironmentVariable(narrow ? "ProgramFiles(x86)" : "ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        program = new[] { "7", "7-preview" }.Select(v => Path.Combine(programs, "PowerShell", v, "pwsh.exe")).FirstOrDefault(File.Exists);
        // Die mitgebrachte PowerShell 7 des Agents hat dieselben Bit wie der Agent.
        if (program is null && Environment.Is64BitProcess != narrow) program = Updates.AgentToolPaths.Find("pwsh", "pwsh.exe");
        if (program is not null) return null;
        return narrow ? "PowerShell 7 in 32 Bit ist auf diesem Gerät nicht installiert. Installiere dort das Paket „PowerShell 7 x86“ von Microsoft oder stell das Skript auf 64 Bit um."
            : "PowerShell 7 ist auf diesem Gerät nicht installiert. Installiere sie dort, zum Beispiel über WinGet mit „Microsoft.PowerShell“, oder stell das Skript auf Windows PowerShell 5.1 um.";
    }

    private static ProcessStartInfo Command(string shell, string program, string script, string? file, ScriptSetupDto? setup, string? mark)
    {
        var windows = OperatingSystem.IsWindows();
        var psi = new ProcessStartInfo(program)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = ConsoleText.Encoding, StandardErrorEncoding = ConsoleText.Encoding, WorkingDirectory = windows ? Environment.SystemDirectory : "/",
        };
        string[] arguments;
        // Der Dienst startet mit einem kurzen Suchpfad, auf dem Mac ohne Homebrew.
        if (!windows) psi.Environment["PATH"] = "/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin:/opt/homebrew/bin";
        // Eingaben stehen nie in der Befehlszeile, die sieht jeder am Gerät.
        if (shell != ScriptShells.PowerShell) foreach (var v in setup?.Values ?? []) psi.Environment[v.Name] = v.Value;
        if (shell == ScriptShells.Cmd) arguments = ["/d", "/c", file!];
        else
        {
            var parts = ScriptSetupDto.Parts(script.ReplaceLineEndings("\n")).ToList();
            string Name(int n) => n == 0 ? Variable : $"{Variable}_{n}";
            for (var n = 0; n < parts.Count; n++) psi.Environment[Name(n)] = parts[n];
            if (shell == ScriptShells.PowerShell && setup is not null)
                // Base64, weil PowerShell 7 aus JSON sonst von selbst Datumswerte macht.
                psi.Environment[ValuesVariable] = JsonSerializer.Serialize((setup.Values ?? []).Select(v => new { n = v.Name, t = v.Type, v = Convert.ToBase64String(Encoding.UTF8.GetBytes(v.Value)) }));
            if (mark is not null) psi.Environment[ScriptVariables.Variable] = JsonSerializer.Serialize(new { mark, all = setup!.All, names = setup.Return ?? [] });
            var names = Enumerable.Range(0, parts.Count).Select(Name).ToList();
            arguments = shell == ScriptShells.PowerShell
                ? ["-NoLogo", "-NoProfile", "-NonInteractive", .. windows ? ["-ExecutionPolicy", "Bypass"] : (string[])[], "-OutputFormat", "Text", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(setup is null ? PowerShellStart : mark is null ? LibraryStart : ScriptVariables.Start(LibraryStart)))]
                : ["-c", $"s={string.Concat(names.Select(n => $"${{{n}}}"))}; unset {string.Join(' ', names)}; eval \"$s\""];
        }
        foreach (var a in arguments) psi.ArgumentList.Add(a);
        return psi;
    }

    /// <summary>Ein breites Fenster, sonst kürzt PowerShell Tabellen auf 80 Zeichen. Am Ende zählt der Code des letzten Programms.</summary>
    private const string PowerShellStart = $$"""
        $ProgressPreference='SilentlyContinue'; {{ConsoleText.PowerShellOutput}}
        try { $b=$Host.UI.RawUI.BufferSize; $b.Width=240; $Host.UI.RawUI.BufferSize=$b } catch { }
        Remove-Variable b -ErrorAction SilentlyContinue; $global:LASTEXITCODE=0
        $s=[scriptblock]::Create($env:{{Variable}}); Remove-Item env:{{Variable}}
        . $s
        exit $LASTEXITCODE
        """;

    /// <summary>
    /// Skripte aus der Bibliothek: Eingaben, die im param-Block stehen, kommen als Parameter an, die übrigen als Variable mit demselben Namen. Kennwörter werden zu SecureString, wenn das Skript einen erwartet.
    /// </summary>
    internal const string LibraryStart = "$ProgressPreference='SilentlyContinue'; " + ConsoleText.PowerShellOutput + "\n" + """
        try { $bastionB=$Host.UI.RawUI.BufferSize; $bastionB.Width=240; $Host.UI.RawUI.BufferSize=$bastionB } catch { }
        $global:LASTEXITCODE=0
        $bastionS=$env:BASTION_SCRIPT; Remove-Item env:BASTION_SCRIPT
        for ($bastionN=1; $true; $bastionN++) { $bastionE='BASTION_SCRIPT_'+$bastionN; $bastionT=[Environment]::GetEnvironmentVariable($bastionE); if ($null -eq $bastionT) { break }; $bastionS+=$bastionT; [Environment]::SetEnvironmentVariable($bastionE,$null) }
        $bastionV=ConvertFrom-Json $env:BASTION_VALUES; Remove-Item env:BASTION_VALUES
        $bastionS=[scriptblock]::Create($bastionS); $bastionP=@{}; $bastionK=@{}
        if ($bastionS.Ast.ParamBlock) { foreach ($bastionE in $bastionS.Ast.ParamBlock.Parameters) { $bastionK[$bastionE.Name.VariablePath.UserPath]=$bastionE.StaticType } }
        foreach ($bastionE in $bastionV) {
          $bastionT=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($bastionE.v))
          if ($bastionE.t -eq 'number') { $bastionT=[double]::Parse($bastionT,[Globalization.CultureInfo]::InvariantCulture); if ([Math]::Abs($bastionT) -lt 1e15 -and $bastionT -eq [Math]::Floor($bastionT)) { $bastionT=[long]$bastionT } }
          elseif ($bastionE.t -eq 'bool') { $bastionT=$bastionT -eq 'true' }
          elseif ($bastionE.t -eq 'date') { $bastionT=[datetime]::Parse($bastionT,[Globalization.CultureInfo]::InvariantCulture) }
          elseif ($bastionE.t -eq 'password' -and $bastionK[$bastionE.n] -eq [Security.SecureString]) { $bastionB=New-Object Security.SecureString; foreach ($bastionC in $bastionT.ToCharArray()) { $bastionB.AppendChar($bastionC) }; $bastionT=$bastionB }
          if ($bastionK.ContainsKey($bastionE.n)) { $bastionP[$bastionE.n]=$bastionT } else { Set-Variable -Name $bastionE.n -Value $bastionT }
        }
        Remove-Variable bastionB,bastionC,bastionE,bastionK,bastionN,bastionT,bastionV -ErrorAction SilentlyContinue
        . $bastionS @bastionP
        exit $LASTEXITCODE
        """;

    /// <summary>Liest bis zum Ende, merkt sich aber nur den Anfang. Sonst füllte ein Skript in einer Schleife den Speicher.</summary>
    private sealed class Head(int max)
    {
        /// <summary>Damit das Skript auch nach sehr viel Ausgabe noch seine Variablen melden kann.</summary>
        private const int MaxTail = 4_000_000;
        private readonly StringBuilder _text = new(), _tail = new();
        private long _size;
        public bool Cut { get; private set; }
        public string Text { get { lock (_text) return _text.ToString().Trim('\r', '\n', ' ', '\uFEFF'); } }

        /// <summary>Nimmt den Abschnitt zwischen den Marken aus der Ausgabe, null = es gibt keinen.</summary>
        public string? Take(string mark)
        {
            lock (_text)
            {
                var tail = _tail.ToString();
                if (tail.LastIndexOf(mark, StringComparison.Ordinal) is not (> 0 and var last) || tail.LastIndexOf(mark, last - 1, StringComparison.Ordinal) is not (>= 0 and var first)) return null;
                var from = (int)Math.Min(int.MaxValue, _size - tail.Length + first);
                var rest = tail[(last + mark.Length)..].TrimStart('\r', '\n');
                _tail.Clear().Append(tail, 0, first).Append(rest);
                _size -= tail.Length - _tail.Length;
                if (from <= _text.Length)
                {
                    _text.Length = from;
                    Cut = rest.Length > max - from;
                    _text.Append(rest, 0, Math.Min(rest.Length, max - from));
                }
                return tail[(first + mark.Length)..last];
            }
        }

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
                        _size += part.Length;
                        _tail.Append(part);
                        if (_tail.Length > 2 * MaxTail) _tail.Remove(0, _tail.Length - MaxTail);
                        if (part.Length > max - _text.Length) (part, Cut) = (part[..(max - _text.Length)], true);
                        _text.Append(part);
                    }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        }
    }
}
