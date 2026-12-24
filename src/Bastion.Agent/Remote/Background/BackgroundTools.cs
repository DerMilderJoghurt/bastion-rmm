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
    private const int MaxBytes = 120 * 1024 * 1024, DefaultDays = 30;
    private static readonly string[] Hosts = ["download.sysinternals.com", "www.nirsoft.net"];
    /// <summary>Klappt das Erneuern nicht, versucht es erst nach dieser Zeit wieder ein Start. Der Knopf versucht es immer.</summary>
    private static readonly TimeSpan RetryAfter = TimeSpan.FromDays(1);
    /// <summary>Je Werkzeug eine Sperre, damit ein Start nicht auf fremde Downloads wartet.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);

    private static string DefaultRoot => Path.Combine(AgentPaths.DefaultDataDirectory(), "background", "tools");

    // Für Tests austauschbar.
    internal string Root { get; init; } = DefaultRoot;
    internal Func<HttpMessageHandler> Handler { get; init; } = () => new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(15) };
    internal TimeProvider Time { get; init; } = TimeProvider.System;
    internal Func<string, string?> Signature { get; init; } = file => OperatingSystem.IsWindows() ? MicrosoftSignature.Problem(file) : null;
    internal Func<string, bool> Running { get; init; } = RunsIn;

    private sealed record Place(string Folder, string Target, Uri Url)
    {
        public string Package => Path.Combine(Folder, "package.zip");
        public string App => Path.Combine(Folder, "app");
        public string Program => Path.Combine(App, Target);
        /// <summary>Kennzeichen, die der Hersteller zum Paket mitschickt. Damit antwortet er ohne neue Fassung nur kurz.</summary>
        public string Mark => Path.Combine(Folder, "package.mark");
        /// <summary>Wann das Erneuern zuletzt nicht geklappt hat (Änderungszeit der Datei).</summary>
        public string Failed => Path.Combine(Folder, "package.failed");
    }

    private Place Locate(BackgroundLaunch launch)
    {
        if (launch.Id is not { Length: > 0 } id || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-') || launch.Target.AsSpan().IndexOfAny("\\/:\"") >= 0)
            throw new InvalidOperationException("Der Auftrag ist unvollständig.");
        if (!Uri.TryCreate(launch.Url, UriKind.Absolute, out var url) || url.Scheme != "https" || !Hosts.Contains(url.Host))
            throw new InvalidOperationException("Diese Adresse ist nicht vorgesehen.");
        return new(Path.Combine(Root, url.Host.Contains("sysinternals") ? "sysinternals" : "nirsoft", id), launch.Target, url);
    }

    private async Task<T> LockedAsync<T>(Place place, Func<Task<T>> work, CancellationToken ct)
    {
        var gate = _gates.GetOrAdd(place.Folder, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try { return await work(); }
        finally { gate.Release(); }
    }

    /// <summary>Pfad des geprüften Programms. Wirft InvalidOperationException mit lesbarem Grund.</summary>
    public async Task<string> PrepareAsync(BackgroundLaunch launch, Action loading, CancellationToken ct)
    {
        var place = Locate(launch);
        return await LockedAsync(place, async () =>
        {
            try
            {
                if (!Usable(place, launch)) { loading(); await RenewAsync(place, launch, ct); }
                else if (Due(place, launch) && !Running(place.Folder))
                {
                    if (!UpToDate(place, launch)) loading();
                    // Ohne Internet oder mit einem defekten Paket tut es auch die ältere Fassung, sie hat die Prüfung schon bestanden.
                    try { await RenewAsync(place, launch, ct); }
                    catch (Exception ex) when (Broken(ex)) { Note(place); logger.LogInformation("{Tool}: keine neuere Fassung geladen: {Message}", launch.Name, ex.Message); }
                }
                Unpack(place.Package, place.App);
                if (!File.Exists(place.Program)) throw new InvalidOperationException(MissingText(launch.Name));
                if (launch.MicrosoftSigned && !Listed(place.Package, launch.Hashes) && Signature(place.Program) is { } problem)
                    throw new InvalidOperationException($"{launch.Name} startet nicht: {problem}");
                return place.Program;
            }
            catch (Exception ex) when (Broken(ex) && ex is not InvalidOperationException) { throw new InvalidOperationException($"{launch.Name} ließ sich nicht vorbereiten: {ex.Message}"); }
        }, ct);
    }

    /// <summary>„Tools aktualisieren“: holt für ein schon geladenes Werkzeug die neueste Fassung. null = es ist nicht geladen.</summary>
    public async Task<BackgroundRefreshed?> RefreshAsync(BackgroundLaunch launch, CancellationToken ct)
    {
        try
        {
            var place = Locate(launch);
            if (!File.Exists(place.Package)) return null;
            return await LockedAsync(place, async () =>
            {
                if (UpToDate(place, launch)) { Touch(place); return new BackgroundRefreshed(launch.Id!, launch.Name, "current"); }
                if (Running(place.Folder)) return new(launch.Id!, launch.Name, "running");
                try { return new(launch.Id!, launch.Name, await RenewAsync(place, launch, ct) ? "updated" : "current"); }
                catch (Exception ex) when (Broken(ex)) { Note(place); return new(launch.Id!, launch.Name, "failed", ex.Message); }
            }, ct);
        }
        catch (Exception ex) when (Broken(ex)) { return new(launch.Id ?? "", launch.Name, "failed", ex.Message); }
    }

    private static bool Broken(Exception ex) => ex is InvalidOperationException or IOException or UnauthorizedAccessException or InvalidDataException;

    private static string MissingText(string name) => $"{name} liegt nicht (mehr) am Gerät. Vermutlich hat der Virenschutz es entfernt, dann braucht es dort eine Ausnahme.";

    // ---------- Was gilt noch? ----------

    private static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
    private static bool Listed(string file, IReadOnlyList<string>? hashes) => hashes is { Count: > 0 } && hashes.Contains(Hash(file), StringComparer.OrdinalIgnoreCase);

    /// <summary>Darf das vorhandene Paket starten? Bei Microsoft entscheidet sonst die Signatur des Programms darin.</summary>
    private static bool Usable(Place place, BackgroundLaunch launch) => File.Exists(place.Package) && (launch.MicrosoftSigned || Listed(place.Package, launch.Hashes));

    /// <summary>Ist es laut Verzeichnis schon die neueste Fassung? Dann braucht es gar keinen Abruf.</summary>
    private static bool UpToDate(Place place, BackgroundLaunch launch) => Listed(place.Package, launch.Current);

    private bool Due(Place place, BackgroundLaunch launch)
    {
        var days = launch.RenewDays ?? DefaultDays;
        if (days < 0) return false;
        var now = Time.GetUtcNow().UtcDateTime;
        if (File.Exists(place.Failed) && now - File.GetLastWriteTimeUtc(place.Failed) < RetryAfter) return false;
        return now - File.GetLastWriteTimeUtc(place.Package) >= TimeSpan.FromDays(days);
    }

    private void Touch(Place place)
    {
        File.SetLastWriteTimeUtc(place.Package, Time.GetUtcNow().UtcDateTime);
        Delete(place.Failed);
    }

    private void Note(Place place)
    {
        try { File.WriteAllText(place.Failed, ""); File.SetLastWriteTimeUtc(place.Failed, Time.GetUtcNow().UtcDateTime); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void Delete(string file)
    {
        try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ---------- Erneuern ----------

    /// <summary>
    /// Lädt neben die vorhandene Fassung, prüft dort alles und tauscht erst dann. Bis dahin ändert sich nichts, auch nicht bei einem Abbruch.
    /// True = neue Fassung, false = es war schon die neueste.
    /// </summary>
    private async Task<bool> RenewAsync(Place place, BackgroundLaunch launch, CancellationToken ct)
    {
        var usable = Usable(place, launch);
        if (usable && UpToDate(place, launch)) { Touch(place); return false; }
        Directory.CreateDirectory(place.Folder);
        var (partial, staging) = (place.Package + ".part", Path.Combine(place.Folder, "new"));
        try
        {
            if (await DownloadAsync(place, launch, partial, usable, ct) is not { } mark) { Touch(place); return false; }
            if (usable && Hash(partial) == Hash(place.Package)) { Remember(place, mark); Touch(place); return false; }
            if (!launch.MicrosoftSigned && !Listed(partial, launch.Hashes))
                throw new InvalidOperationException($"Die Prüfsumme von {launch.Name} stimmt nicht mit der geprüften Fassung überein. Vermutlich gibt es eine neue Version, die noch nicht im Verzeichnis steht. {(usable ? "Es bleibt bei der vorhandenen Fassung." : "Das Programm wird nicht gestartet.")}");
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            Unpack(partial, staging);
            var program = Path.Combine(staging, launch.Target);
            if (!File.Exists(program)) throw new InvalidOperationException(MissingText(launch.Name));
            if (launch.MicrosoftSigned && !Listed(partial, launch.Hashes) && Signature(program) is { } problem) throw new InvalidOperationException($"Die neue Fassung von {launch.Name} besteht die Prüfung nicht: {problem}");
            // Ab hier zählt das neue Paket. Gelingt der Rest nicht ganz, stellt der nächste Start den Ordner daraus wieder her.
            File.Move(partial, place.Package, overwrite: true);
            Remember(place, mark);
            Touch(place);
            try
            {
                if (Directory.Exists(place.App)) Directory.Delete(place.App, true);
                Directory.Move(staging, place.App);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogDebug("{Tool}: Ordner nicht getauscht: {Message}", launch.Name, ex.Message); }
            logger.LogInformation("{Tool} von {Host} geladen", launch.Name, place.Url.Host);
            return true;
        }
        finally
        {
            Delete(partial);
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void Remember(Place place, string mark)
    {
        if (mark.Length == 0) Delete(place.Mark);
        else File.WriteAllText(place.Mark, mark);
    }

    /// <summary>Lädt nach partial. null = der Hersteller hat nichts Neueres, sonst sein Kennzeichen für das nächste Mal (leer, wenn er keins schickt).</summary>
    private async Task<string?> DownloadAsync(Place place, BackgroundLaunch launch, string partial, bool compare, CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient(Handler()) { Timeout = TimeSpan.FromMinutes(5) };
            using var request = new HttpRequestMessage(HttpMethod.Get, place.Url);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
            // NirSoft gibt die Dateien nur heraus, wenn die Anfrage von der eigenen Seite kommt.
            if (launch.Referer is { Length: > 0 } referer) request.Headers.Referrer = new Uri(referer);
            if (compare && File.Exists(place.Mark) && File.ReadAllText(place.Mark) is { Length: > 0 and < 200 } known)
            {
                if (known.StartsWith("etag ", StringComparison.Ordinal)) request.Headers.TryAddWithoutValidation("If-None-Match", known[5..]);
                else if (known.StartsWith("date ", StringComparison.Ordinal)) request.Headers.TryAddWithoutValidation("If-Modified-Since", known[5..]);
            }
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (compare && response.StatusCode == HttpStatusCode.NotModified) return null;
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"{launch.Name} ließ sich nicht laden: {place.Url.Host} antwortet mit {(int)response.StatusCode}.");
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
            return response.Headers.ETag is { } etag ? "etag " + etag : response.Content.Headers.LastModified is { } date ? "date " + date.ToString("R") : "";
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new InvalidOperationException($"{launch.Name} ließ sich nicht laden. Das Gerät muss {place.Url.Host} erreichen: {ex.Message}");
        }
    }

    /// <summary>Läuft ein Programm aus diesem Ordner? Es wird nie beendet, das Erneuern wartet dann.</summary>
    private static bool RunsIn(string folder)
    {
        var start = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        foreach (var process in System.Diagnostics.Process.GetProcesses())
            using (process)
                try { if (process.MainModule?.FileName.StartsWith(start, StringComparison.OrdinalIgnoreCase) == true) return true; }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
        return false;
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
        try { return Directory.Exists(DefaultRoot) ? Directory.EnumerateFiles(DefaultRoot, "package.zip", SearchOption.AllDirectories).Select(f => Path.GetFileName(Path.GetDirectoryName(f)!)).ToList() : []; }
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
