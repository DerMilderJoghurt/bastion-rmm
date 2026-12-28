using System.Net;
using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Bastion.Agent.Actions;
using Bastion.Agent.Services;
using Bastion.Agent.Updates;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Uninstall;

/// <summary>
/// Meldet unter Windows nach der Deinstallation, ob der Agent wirklich weg ist (ab 0.95.0). Dann gibt es weder den Dienst noch seine
/// Programmdatei. Deshalb liegt vorher eine Kopie in einem eigenen Ordner, den das Skript am Ende startet und danach löscht.
/// </summary>
public static class UninstallReporter
{
    public const string Command = "report-uninstall";
    internal const string Program = "bastion-uninstall.exe", JobFile = "report.json", OutputFile = "output.txt", CodeFile = "code.txt", ProblemsFile = "problems.txt";

    /// <param name="Notes">Was dem Agent vor dem Skript auffiel.</param>
    internal sealed record Job(string ServerUrl, string Thumbprint, Guid AgentId, string Ticket, string InstallDir, string DataDir, IReadOnlyList<string> Notes);

    /// <summary>So lange versucht es das Gerät, wenn es den Server nicht erreicht.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Neuer Ordner, in den nur SYSTEM und Administratoren schreiben dürfen. In den Temp-Ordner von Windows darf jeder Benutzer etwas legen,
    /// etwa eine DLL, die das Programm dort mit laden würde.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static string NewFolder(string temp)
    {
        var folder = new DirectoryInfo(Path.Combine(temp, $"bastion-uninstall-{Guid.NewGuid():N}"));
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            security.AddAccessRule(new(new SecurityIdentifier(sid, null), FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        folder.Create(security);
        return folder.FullName;
    }

    /// <summary>Legt das Programm und den Beleg in den Ordner.</summary>
    internal static void Prepare(string folder, string program, Job job)
    {
        File.Copy(program, Path.Combine(folder, Program));
        File.WriteAllText(Path.Combine(folder, JobFile), JsonSerializer.Serialize(job));
    }

    /// <summary>Aufruf aus dem Skript. Ende mit 0, wenn der Server das Ergebnis hat.</summary>
    public static int Run(string? folder)
    {
        if (!OperatingSystem.IsWindows() || folder is null) return 1;
        return RunAsync(folder, Services, TimeSpan.FromSeconds(60), Patience, paths => RestartCleanup.ScheduleAsync(folder, paths)).GetAwaiter().GetResult();
    }

    internal static async Task<int> RunAsync(string folder, Func<IReadOnlyList<UninstallLeftDto>> services, TimeSpan settle, TimeSpan patience, Func<IReadOnlyList<string>, Task<string?>>? atRestart = null)
    {
        if (ReadText(Path.Combine(folder, JobFile)) is not { Length: > 0 } text || JsonSerializer.Deserialize<Job>(text) is not { } job) return 1;
        var report = await CollectAsync(folder, job, services, settle, atRestart);
        return await SendAsync(job, report, patience) ? 0 : 1;
    }

    /// <summary>Sieht nach, was noch da ist. Beendete Programme geben ihre Dateien erst nach einem Moment frei, deshalb mehrmals.</summary>
    /// <param name="atRestart">Lässt Ordner, die ein Programm festhält, beim nächsten Neustart löschen. Gibt zurück, warum das nicht geht, sonst null.</param>
    internal static async Task<UninstallReportDto> CollectAsync(string folder, Job job, Func<IReadOnlyList<UninstallLeftDto>> services, TimeSpan settle, Func<IReadOnlyList<string>, Task<string?>>? atRestart = null)
    {
        var log = new List<string>(job.Notes);
        log.AddRange(Lines(Path.Combine(folder, OutputFile)));
        List<UninstallLeftDto> left;
        IReadOnlyList<UninstallLeftDto> found;
        string? lastError;
        var until = DateTime.UtcNow + settle;
        while (true)
        {
            (left, lastError) = ([], null);
            foreach (var (kind, path) in new[] { (UninstallLeft.Program, job.InstallDir), (UninstallLeft.Data, job.DataDir) })
            {
                if (!Directory.Exists(path)) continue;
                try { AgentUninstaller.RequireSafe(path); Directory.Delete(path, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { lastError = ex.Message; }
                if (Directory.Exists(path)) left.Add(new(kind, path));
            }
            found = services();
            if (left.Count == 0 && found.Count == 0 || DateTime.UtcNow >= until) break;
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
        if (lastError is not null) log.Add(lastError);
        foreach (var path in left.Select(l => l.Detail!)) log.AddRange(Some(path));
        // Läuft der Agent noch, bleibt alles für den nächsten Versuch.
        var restart = false;
        if (left.Count > 0 && atRestart is not null && found.All(s => s.Kind == UninstallLeft.Service))
        {
            var problem = await atRestart([.. left.Select(l => l.Detail!)]);
            restart = problem is null;
            log.Add(problem ?? "Den Rest löscht Windows beim nächsten Neustart.");
        }
        var others = Lines(Path.Combine(folder, ProblemsFile)).Select(l => new UninstallLeftDto(UninstallLeft.Other, l)).ToList();
        // Ein Dienst ohne Programm kann nicht mehr starten. Windows streicht ihn spätestens beim nächsten Neustart.
        var gone = left.Count == 0 && found.All(s => s.Kind == UninstallLeft.Service);
        return new(job.AgentId, job.Ticket, gone && others.Count == 0, [.. left, .. found, .. others], int.TryParse(ReadText(Path.Combine(folder, CodeFile))?.Trim(), out var code) ? code : null,
            log.Count == 0 ? null : string.Join('\n', log.Select(LogSecrets.Mask)), restart);
    }

    [SupportedOSPlatform("windows")]
    private static List<UninstallLeftDto> Services()
    {
        var left = new List<UninstallLeftDto>();
        foreach (var name in new[] { AgentUpdater.WindowsServiceName, Guard.GuardKeeper.ServiceName })
        {
            try
            {
                using var service = new System.ServiceProcess.ServiceController(name);
                left.Add(new(service.Status == System.ServiceProcess.ServiceControllerStatus.Stopped ? UninstallLeft.Service : UninstallLeft.Process, name));
            }
            catch (InvalidOperationException) { } // gibt es nicht mehr
        }
        return left;
    }

    /// <summary>Die ersten Dateien, die geblieben sind. Daran sieht man, welches Programm den Ordner festhält.</summary>
    private static IEnumerable<string> Some(string path)
    {
        try { return Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Take(10).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return [ex.Message]; }
    }

    private static string? ReadText(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static List<string> Lines(string path) => [.. (ReadText(path) ?? "").Split('\n').Select(l => l.Trim('\r', '\0', ' ')).Where(l => l.Length > 0)];

    internal static async Task<bool> SendAsync(Job job, UninstallReportDto report, TimeSpan patience)
    {
        var certificates = new ServerCertificateValidator(Options.Create(new AgentOptions { ServerCertificateThumbprint = job.Thumbprint }));
        using var http = new HttpClient(certificates.CreateHandler()) { Timeout = TimeSpan.FromSeconds(30) };
        var url = new Uri(new Uri(job.ServerUrl), AgentProtocol.UninstalledPath);
        var until = DateTime.UtcNow + patience;
        for (var wait = TimeSpan.FromSeconds(2); ; wait = TimeSpan.FromSeconds(Math.Min(60, wait.TotalSeconds * 2)))
        {
            try
            {
                using var response = await http.PostAsJsonAsync(url, report);
                if (response.IsSuccessStatusCode) return true;
                // Der Beleg gilt nicht mehr, etwa weil jemand den Eintrag gelöscht hat.
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest) return false;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { }
            if (DateTime.UtcNow + wait >= until) return false;
            await Task.Delay(wait);
        }
    }
}
