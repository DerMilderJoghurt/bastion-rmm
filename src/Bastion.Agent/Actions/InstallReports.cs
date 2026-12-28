using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Was aus Installationen, Aktualisierungen und Deinstallationen wurde, die Bastion gestartet hat (ab Agent 0.82.0). Bei einem Fehler geht das Protokoll mit,
/// ein Erfolg erledigt frühere Fehler. Ist der Server nicht erreichbar, warten die Meldungen.
/// </summary>
public static class InstallReports
{
    private const int Max = 500;
    private static readonly Channel<InstallReportDto> Waiting = Channel.CreateBounded<InstallReportDto>(new BoundedChannelOptions(Max) { FullMode = BoundedChannelFullMode.DropOldest });

    internal static ChannelReader<InstallReportDto> Reader => Waiting.Reader;

    /// <summary>Schickt die Meldungen, solange die Verbindung steht. Eine, die dabei hängen bleibt, wartet auf die nächste Verbindung.</summary>
    internal static async Task SendAsync(Func<InstallReportDto, Task> send, ILogger logger, CancellationToken ct)
    {
        try
        {
            while (await Waiting.Reader.WaitToReadAsync(ct))
            {
                if (!Waiting.Reader.TryPeek(out var report)) continue;
                try { await send(report); }
                catch (Microsoft.AspNetCore.SignalR.HubException ex) { logger.LogDebug("Ergebnis der Installation nicht angenommen: {Message}", ex.Message); } // Server vor 0.76.1
                if (Waiting.Reader.TryPeek(out var first) && ReferenceEquals(first, report)) Waiting.Reader.TryRead(out _);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or IOException) { }
    }

    /// <param name="error">null = hat geklappt.</param>
    /// <param name="output">Ausgabe des Paketprogramms.</param>
    /// <param name="log">Protokoll des Installationsprogramms, wenn es eins geschrieben hat.</param>
    /// <param name="program">Nur eigene Pakete: Eintrag in der Programmliste danach.</param>
    public static void Add(string action, string key, string title, string source, string? error, int? code, string? output, string? log = null, string? version = null, string? jobId = null, bool asUser = false, bool custom = false, SoftwareDto? program = null)
        => Waiting.Writer.TryWrite(Create(action, key, title, source, error, code, output, log, version, jobId, asUser, custom) with { Program = program });

    /// <summary>Ein Windows-Update, für das es nichts mehr zu tun gab. Ok, weil nichts fehlschlug.</summary>
    public static void AddGone(string key, string title, string gone, string? jobId)
        => Waiting.Writer.TryWrite(Create(InstallActions.Upgrade, key, title, "windows", null, null, null, null, null, jobId, false, false) with { Gone = gone });

    /// <summary>Ein Windows-Update, das Windows installiert hat, aber nicht ohne Fehler.</summary>
    public static void AddPartial(string key, string title, int code, string? jobId)
        => Waiting.Writer.TryWrite(Create(InstallActions.Upgrade, key, title, "windows", null, code == 0 ? null : code, null, null, null, jobId, false, false) with { Partial = true });

    internal static InstallReportDto Create(string action, string key, string title, string source, string? error, int? code, string? output, string? log, string? version, string? jobId, bool asUser, bool custom)
    {
        var report = new InstallReportDto(action, key, title, source, error is null, DateTimeOffset.UtcNow, version, code, JobId: jobId, AsUser: asUser, Custom: custom);
        if (error is null) return report;
        var text = new StringBuilder(output?.TrimEnd());
        if (!string.IsNullOrWhiteSpace(log)) text.Append(text.Length > 0 ? "\n\n" : "").Append(InstallerLog.Heading).Append('\n').Append(log.Trim());
        return report with { Message = InstallLog.Mask(error.Length > 1000 ? error[..1000] + " …" : error), Inner = source == "winget" ? InstallCauses.InnerCode(output) : null, Log = text.Length > 0 ? InstallLog.Pack(text.ToString()) : null };
    }
}

/// <summary>Lässt Installationsprogramme ein Protokoll schreiben und liest es nach einem Fehler.</summary>
internal static partial class InstallerLog
{
    public const string Heading = "[protokoll] Protokoll des Installationsprogramms";
    private const long MaxBytes = 64 * 1024 * 1024;

    /// <summary>Eigener Ordner im Datenverzeichnis. Darin liegt nichts, was länger als bis zum Ende des Laufs gebraucht wird.</summary>
    private static string Folder()
    {
        var folder = Path.Combine(AgentPaths.DefaultDataDirectory(), "installer-logs");
        Directory.CreateDirectory(folder);
        // Reste eines Laufs, den ein Neustart beendet hat.
        foreach (var old in new DirectoryInfo(folder).EnumerateFiles().Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))) try { old.Delete(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return folder;
    }

    /// <summary>Freier Dateiname oder null, wenn sich der Ordner nicht anlegen lässt.</summary>
    public static string? NewFile()
    {
        try { return Path.Combine(Folder(), Guid.NewGuid().ToString("N") + ".log"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>winget reicht „--log“ an das Installationsprogramm weiter. Im Konto des Benutzers geht das nicht, der darf in den Ordner nicht schreiben.</summary>
    public static (PackageCommand Command, string? File) For(PackageCommand command, bool asUser)
        => command.Tool == "winget" && !asUser && !command.Args.Any(a => a is "--log" or "-o" || a.StartsWith("--log=", StringComparison.Ordinal)) && NewFile() is { } file
            ? (command with { Args = [.. command.Args, "--log", file] }, file) : (command, null);

    /// <summary>Schalter für Installationsprogramme, die Bastion direkt startet: Windows Installer und die Deinstallation von Inno Setup. NSIS schreibt keins.</summary>
    public static (string Arguments, string? File) For(string program, string arguments)
    {
        var msi = Path.GetFileName(program.Replace('\\', '/')).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase);
        if (!msi && !arguments.StartsWith("/VERYSILENT", StringComparison.Ordinal) || Logs().IsMatch(arguments) || NewFile() is not { } file) return (arguments, null);
        return (msi ? $"{arguments} /l*v \"{file}\"" : $"{arguments} /LOG=\"{file}\"", file);
    }

    /// <summary>Liest das Protokoll und löscht es. null, wenn das Programm keins geschrieben hat.</summary>
    public static string? Take(string? file)
    {
        if (file is null) return null;
        try
        {
            if (!File.Exists(file)) return null;
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (stream.Length is 0 or > MaxBytes) return null;
                var data = new byte[stream.Length];
                return InstallLog.Decode(data.AsSpan(0, stream.ReadAtLeast(data, data.Length, throwOnEndOfStream: false)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        finally { try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    [GeneratedRegex(@"(?:^|\s)/(?:l|log)(?:[\*a-z!+]*\s|=)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] internal static partial Regex Logs();
}
