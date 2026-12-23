using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Remote.Background;

/// <summary>
/// Holt Werkzeuge für den Hintergrundmodus direkt beim Hersteller und prüft sie vor jedem Start: Prüfsumme des Pakets oder Signatur von
/// Microsoft. Weder Bastion noch der Server geben die Programme weiter, das erlauben ihre Lizenzen nicht.
/// </summary>
public sealed class BackgroundTools(ILogger<BackgroundTools> logger)
{
    private const int MaxBytes = 120 * 1024 * 1024;
    private static readonly string[] Hosts = ["download.sysinternals.com", "www.nirsoft.net"];
    /// <summary>So alt darf ein Sysinternals-Paket werden, dann fragt das Gerät nach einer neueren Fassung.</summary>
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);
    private readonly SemaphoreSlim _gate = new(1, 1);

    private static string Root => Path.Combine(AgentPaths.DefaultDataDirectory(), "background", "tools");

    /// <summary>Pfad des geprüften Programms. Wirft InvalidOperationException mit lesbarem Grund.</summary>
    public async Task<string> PrepareAsync(BackgroundLaunch launch, Action loading, CancellationToken ct)
    {
        if (launch.Id is not { Length: > 0 } id || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-') || launch.Target.AsSpan().IndexOfAny("\\/:\"") >= 0)
            throw new InvalidOperationException("Der Auftrag ist unvollständig.");
        if (!Uri.TryCreate(launch.Url, UriKind.Absolute, out var url) || url.Scheme != "https" || !Hosts.Contains(url.Host))
            throw new InvalidOperationException("Diese Adresse ist nicht vorgesehen.");
        await _gate.WaitAsync(ct);
        try
        {
            var folder = Path.Combine(Root, url.Host.Contains("sysinternals") ? "sysinternals" : "nirsoft", id);
            var package = Path.Combine(folder, "package.zip");
            var program = Path.Combine(folder, "app", launch.Target);
            var known = File.Exists(package) && Accepted(package, launch) is null;
            if (known && launch.MicrosoftSigned && File.GetLastWriteTimeUtc(package) < DateTime.UtcNow - MaxAge) known = false;
            if (!known)
            {
                loading();
                try { await DownloadAsync(url, launch, folder, package, ct); }
                // Ohne Internet tut es auch die ältere Fassung, wenn sie die Prüfung besteht.
                catch (InvalidOperationException) when (launch.MicrosoftSigned && File.Exists(package)) { logger.LogInformation("{Tool}: keine neuere Fassung geladen", launch.Name); }
            }
            Unpack(package, Path.Combine(folder, "app"));
            if (!File.Exists(program)) throw new InvalidOperationException(MissingText(launch.Name));
            if (launch.MicrosoftSigned && !HashMatches(package, launch) && OperatingSystem.IsWindows() && MicrosoftSignature.Problem(program) is { } problem)
                throw new InvalidOperationException($"{launch.Name} startet nicht: {problem}");
            return program;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new InvalidOperationException($"{launch.Name} ließ sich nicht vorbereiten: {ex.Message}");
        }
        finally { _gate.Release(); }
    }

    private static string MissingText(string name) => $"{name} liegt nicht (mehr) am Gerät. Vermutlich hat der Virenschutz es entfernt, dann braucht es dort eine Ausnahme.";

    private static bool HashMatches(string file, BackgroundLaunch launch)
    {
        using var stream = File.OpenRead(file);
        var hash = Convert.ToHexStringLower(SHA256.HashData(stream));
        return launch.Hashes?.Contains(hash, StringComparer.OrdinalIgnoreCase) == true;
    }

    /// <summary>Null, wenn das Paket starten darf. Bei Microsoft entscheidet sonst die Signatur des Programms darin.</summary>
    private static string? Accepted(string file, BackgroundLaunch launch)
        => launch.MicrosoftSigned || HashMatches(file, launch) ? null
            : $"Die Prüfsumme von {launch.Name} stimmt nicht mit der geprüften Fassung überein. Vermutlich gibt es eine neue Version, die noch nicht im Verzeichnis steht. Das Programm wird nicht gestartet.";

    private async Task DownloadAsync(Uri url, BackgroundLaunch launch, string folder, string package, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var partial = package + ".part";
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(15) }) { Timeout = TimeSpan.FromMinutes(5) };
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
            // NirSoft gibt die Dateien nur heraus, wenn die Anfrage von der eigenen Seite kommt.
            if (launch.Referer is { Length: > 0 } referer) request.Headers.Referrer = new Uri(referer);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"{launch.Name} ließ sich nicht laden: {url.Host} antwortet mit {(int)response.StatusCode}.");
            if (response.Content.Headers.ContentLength > MaxBytes) throw new InvalidOperationException($"{launch.Name} ist zu groß.");
            await using (var source = await response.Content.ReadAsStreamAsync(ct))
            await using (var target = File.Create(partial))
            {
                var buffer = new byte[81920];
                int n;
                while ((n = await source.ReadAsync(buffer, ct)) > 0)
                {
                    if (target.Length + n > MaxBytes) throw new InvalidOperationException($"{launch.Name} ist zu groß.");
                    await target.WriteAsync(buffer.AsMemory(0, n), ct);
                }
            }
            if (Accepted(partial, launch) is { } problem) throw new InvalidOperationException(problem);
            File.Move(partial, package, overwrite: true);
            File.SetLastWriteTimeUtc(package, DateTime.UtcNow);
            logger.LogInformation("{Tool} von {Host} geladen", launch.Name, url.Host);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new InvalidOperationException($"{launch.Name} ließ sich nicht laden. Das Gerät muss {url.Host} erreichen: {ex.Message}");
        }
        finally { try { File.Delete(partial); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    /// <summary>Vor jedem Start frisch aus dem geprüften Paket: Was sich am Programm verändert hat, wird dabei ersetzt.</summary>
    internal static void Unpack(string package, string folder)
    {
        using var zip = ZipFile.OpenRead(package);
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        foreach (var entry in zip.Entries.Where(e => e.Name.Length > 0))
        {
            var target = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Das Paket enthält einen ungültigen Pfad.");
            if (entry.Length > MaxBytes) throw new InvalidDataException("Eine Datei im Paket ist zu groß.");
            using var data = new MemoryStream();
            using (var source = entry.Open()) source.CopyTo(data);
            var bytes = data.GetBuffer().AsSpan(0, (int)data.Length);
            // Läuft das Programm schon, ist die Datei gesperrt. Ist sie unverändert, muss sie auch nicht neu geschrieben werden.
            if (File.Exists(target) && new FileInfo(target).Length == data.Length && bytes.SequenceEqual(File.ReadAllBytes(target))) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, bytes);
        }
    }

    /// <summary>Schon geladene Werkzeuge, für das „geladen“ in der Liste.</summary>
    public static IReadOnlyList<string> Loaded()
    {
        try { return Directory.Exists(Root) ? Directory.EnumerateFiles(Root, "package.zip", SearchOption.AllDirectories).Select(f => Path.GetFileName(Path.GetDirectoryName(f)!)).ToList() : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Sysinternals fragt sonst bei jedem Werkzeug nach der Lizenz. Zugestimmt hat der Techniker schon in Bastion.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static void AcceptEula(string name)
    {
        foreach (var path in new[] { @"Software\Sysinternals", @"Software\Sysinternals\" + name.Replace('\\', ' ') })
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(path);
            key.SetValue("EulaAccepted", 1, Microsoft.Win32.RegistryValueKind.DWord);
        }
    }
}
