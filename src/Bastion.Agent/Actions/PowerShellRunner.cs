using System.Diagnostics;
using System.Text;

namespace Bastion.Agent.Actions;

/// <summary>
/// Führt ein festes PowerShell-Skript des Agents aus (Windows PowerShell 5.1, immer vorhanden, mit <c>program</c> auch PowerShell 7). Werte aus dem Browser
/// kommen nie in den Skripttext, sondern als Umgebungsvariablen <c>BASTION_ARG_*</c>; das Skript liest sie mit $env:.
/// </summary>
public static class PowerShellRunner
{
    private const int MaxCommand = 28_000;

    public sealed record Result(int ExitCode, string Output, string Error);

    public static async Task<Result> RunAsync(string script, IReadOnlyDictionary<string, string>? args = null, TimeSpan? timeout = null, Action<string>? onLine = null, string? program = null)
    {
        var exe = program ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        // Fehler als Text auf stderr, Ausgabe als UTF-8 (sonst kommen Umlaute in der OEM-Codepage).
        var full = "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.Encoding]::UTF8\n" + script;
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        var command = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
        // Eine Befehlszeile darf unter Windows höchstens 32.767 Zeichen lang sein. Lange Skripte (ab 0.103.0) reisen deshalb als Umgebungsvariable.
        if (command.Length > MaxCommand)
        {
            psi.Environment["BASTION_SCRIPT"] = full;
            command = Convert.ToBase64String(Encoding.Unicode.GetBytes(". ([ScriptBlock]::Create($env:BASTION_SCRIPT))"));
        }
        foreach (var a in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", command }) psi.ArgumentList.Add(a);
        foreach (var (key, value) in args ?? new Dictionary<string, string>())
            psi.Environment[key.StartsWith(Part, StringComparison.Ordinal) ? key : "BASTION_ARG_" + key.ToUpperInvariant()] = value;

        using var p = VerboseLog.Start(psi) ?? throw new InvalidOperationException("PowerShell ließ sich nicht starten.");
        var stdout = onLine is null ? p.StandardOutput.ReadToEndAsync() : ReadLinesAsync(p.StandardOutput, onLine);
        var stderr = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(60));
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw new TimeoutException("PowerShell hat nicht rechtzeitig geantwortet.");
        }
        return new Result(p.ExitCode, (await stdout).Trim(), CleanError(await stderr));
    }

    private const string Part = "BASTION_PART_";
    /// <summary>Größer darf eine Umgebungsvariable unter Windows nicht sein (32767 mit Nullzeichen).</summary>
    private const int MaxPart = 30_000;
    private const string LongStart = """
        $bastionText = @('', '')
        foreach ($k in 0, 1) {
          for ($n = 0; $true; $n++) {
            $e = 'BASTION_PART_' + $k + '_' + $n
            $t = [Environment]::GetEnvironmentVariable($e)
            if ($null -eq $t) { break }
            $bastionText[$k] += $t
            [Environment]::SetEnvironmentVariable($e, $null)
          }
        }
        . ([scriptblock]::Create($bastionText[0]))
        """;

    /// <summary>
    /// Für lange Skripte und Aufträge, die nicht in eine Befehlszeile passen: Beides kommt in Stücken über die Umgebung und ist dort gleich nach dem Lesen wieder weg.
    /// Das Skript findet seinen Auftrag in <c>$bastionText[1]</c>. In einer Befehlszeile, im Log oder in einer Datei steht er nie.
    /// </summary>
    public static Task<Result> RunLongAsync(string script, string order, TimeSpan timeout, string? program = null)
    {
        var parts = new Dictionary<string, string>();
        foreach (var (text, k) in new[] { (script.ReplaceLineEndings("\n"), 0), (order, 1) })
            for (int at = 0, n = 0; at < text.Length; n++)
            {
                var length = Math.Min(MaxPart, text.Length - at);
                if (at + length < text.Length && char.IsHighSurrogate(text[at + length - 1])) length--;
                parts[$"{Part}{k}_{n}"] = text.Substring(at, length);
                at += length;
            }
        return RunAsync(LongStart, parts, timeout, program: program);
    }

    private static async Task<string> ReadLinesAsync(StreamReader reader, Action<string> onLine)
    {
        var all = new StringBuilder();
        while (await reader.ReadLineAsync() is { } line) { all.Append(line).Append('\n'); onLine(line); }
        return all.ToString();
    }

    /// <summary>Meldet PowerShell Fehler als XML, der Text daraus.</summary>
    internal static string ErrorText(string error)
    {
        if (!error.StartsWith("#< CLIXML", StringComparison.Ordinal) || !error.Contains("<S S=\"Error\">", StringComparison.Ordinal)) return error;
        var sb = new StringBuilder();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(error, "<S S=\"Error\">(.*?)</S>"))
            sb.Append(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Replace("_x000D__x000A_", "\n"));
        return sb.ToString();
    }

    /// <summary>Aus der PowerShell-Fehlerausgabe nur die eigentliche Meldung (ohne CategoryInfo/FullyQualifiedErrorId).</summary>
    internal static string CleanError(string error)
    {
        if (string.IsNullOrWhiteSpace(error)) return "";
        error = ErrorText(error);
        var first = error.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("At line", StringComparison.Ordinal)
            && !l.StartsWith("In Zeile", StringComparison.Ordinal) && !l.StartsWith('+')) ?? error.Trim();
        return first.Length > 500 ? first[..500] : first;
    }
}
