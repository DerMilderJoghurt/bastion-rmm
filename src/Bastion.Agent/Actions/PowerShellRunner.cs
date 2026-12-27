using System.Diagnostics;
using System.Text;

namespace Bastion.Agent.Actions;

/// <summary>
/// Führt ein festes PowerShell-Skript des Agents aus (Windows PowerShell 5.1, immer vorhanden, mit <c>program</c> auch PowerShell 7). Werte aus dem Browser
/// kommen nie in den Skripttext, sondern als Umgebungsvariablen <c>BASTION_ARG_*</c>; das Skript liest sie mit $env:.
/// </summary>
public static class PowerShellRunner
{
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
        foreach (var a in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand",
            Convert.ToBase64String(Encoding.Unicode.GetBytes(full)) })
            psi.ArgumentList.Add(a);
        foreach (var (key, value) in args ?? new Dictionary<string, string>())
            psi.Environment["BASTION_ARG_" + key.ToUpperInvariant()] = value;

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
