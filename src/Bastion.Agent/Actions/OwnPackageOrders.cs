using System.Collections.Frozen;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Agent.Services;
using Bastion.Shared.Contracts;
using Bastion.Shared.Crypto;

namespace Bastion.Agent.Actions;

/// <summary>
/// Nimmt Aufträge für eigene Pakete an und lädt ihre Dateien (ab 0.98.0). Angenommen wird nur, was der Server für genau dieses Gerät unterschrieben hat, und
/// jede Datei muss zur Prüfsumme aus dem unterschriebenen Auftrag passen.
/// </summary>
public sealed class OwnPackageOrders(AgentStateStore store, ServerCertificateValidator certificates, ILogger<OwnPackageOrders> logger)
{
    /// <summary>Beginnt so eine Meldung, erkennt Bastion daran die Ursache, siehe <see cref="InstallCauses"/>.</summary>
    internal const string NotLoaded = "Die Paketdatei ließ sich nicht laden: ", NotSigned = "Der Auftrag passt nicht zur Unterschrift von Bastion";
    /// <summary>So lange wartet das Gerät insgesamt, wenn der Server gerade nicht liefern kann oder die Verbindung weg ist.</summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromMinutes(60);
    private const int MaxServerErrors = 4;
    private static readonly FrozenSet<string> Reserved = new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Pause vor dem nächsten Versuch, für Tests kürzer.</summary>
    internal Func<TimeSpan, Task> Wait { get; init; } = time => Task.Delay(time);

    /// <summary>Liest und prüft einen Auftrag. Der Fehlertext geht an den Server und steht dort in der History.</summary>
    public (OwnPackageOrder? Order, string? Refusal) Read(IReadOnlyDictionary<string, string> args)
    {
        if (store.Load() is not { } state) return (null, "Der Agent ist nicht registriert.");
        var (order, refusal) = Read(args, state, DateTimeOffset.UtcNow);
        if (refusal is not null) logger.LogWarning("Eigenes Paket abgelehnt: {Reason}", refusal);
        return (order, refusal);
    }

    internal static (OwnPackageOrder? Order, string? Refusal) Read(IReadOnlyDictionary<string, string> args, AgentState state, DateTimeOffset now)
    {
        var (json, signature) = (args.GetValueOrDefault(OwnPackaging.OrderArg) ?? "", args.GetValueOrDefault(OwnPackaging.SignatureArg) ?? "");
        if (!Signed(json, signature, state.UpdatePublicKey)) return (null, NotSigned + ".");
        OwnPackageOrder? order;
        try { order = JsonSerializer.Deserialize<OwnPackageOrder>(json, OwnPackaging.Json); }
        catch (JsonException) { order = null; }
        if (order is null) return (null, "Diesen Auftrag versteht der Agent nicht. Ist er aktuell?");
        if (order.Agent != state.AgentId) return (null, NotSigned + ", er gilt für ein anderes Gerät.");
        if (order.Until < now) return (null, "Der Auftrag ist abgelaufen. Geht die Uhr dieses Geräts richtig?");
        if (order.Action is not (InstallActions.Install or InstallActions.Upgrade or InstallActions.Uninstall)) return (null, "Diesen Auftrag kennt der Agent nicht. Ist er aktuell?");
        if (order.Files.Count > OwnPackaging.MaxFiles || order.Action != InstallActions.Uninstall && order.Files.Count == 0) return (null, "Der Auftrag nennt keine Installationsdatei.");
        foreach (var f in order.Files)
            if (!ValidName(f.Name) || f.Size < 0 || f.Sha256.Length != 64 || !f.Sha256.All(char.IsAsciiHexDigit)) return (null, $"„{f.Name}“ geht als Dateiname nicht.");
        if (order.Files.DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Count() != order.Files.Count) return (null, "Zwei Dateien des Pakets heißen gleich.");
        return (order, null);
    }

    private static bool Signed(string json, string signature, string? key)
    {
        if (string.IsNullOrEmpty(key) || json.Length == 0 || signature.Length == 0) return false;
        try { return Ed25519.Verify(Convert.FromBase64String(key), UpdateSignature.OwnPackagePayload(json), Convert.FromBase64String(signature)); }
        catch (FormatException) { return false; }
    }

    /// <summary>Reiner Dateiname ohne Ordner, damit nichts neben dem Paketordner landet.</summary>
    internal static bool ValidName(string name)
        => name.Length is > 0 and <= 200 && name.Trim() == name && !name.EndsWith('.') && !name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)) && !Reserved.Contains(name.Split('.')[0]);

    // ---------- Laden ----------

    /// <summary>Lädt alle Dateien in den Ordner.</summary>
    /// <returns>Fehlertext oder null.</returns>
    internal async Task<string?> LoadAsync(OwnPackageOrder order, string folder, Action<string> note, CancellationToken ct)
    {
        var state = store.Load() ?? throw new InvalidOperationException("Der Agent ist nicht registriert.");
        using var server = new HttpClient(certificates.CreateHandler()) { BaseAddress = new Uri(state.ServerUrl), Timeout = Timeout.InfiniteTimeSpan };
        server.DefaultRequestHeaders.Add(AgentProtocol.AgentIdHeader, state.AgentId.ToString());
        server.DefaultRequestHeaders.Add(AgentProtocol.AgentSecretHeader, state.AgentSecret);
        // Zum Speicher gehen keine Zugangsdaten des Agents mit.
        using var direct = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
        return await LoadAsync(order, folder, server, direct, note, ct);
    }

    internal async Task<string?> LoadAsync(OwnPackageOrder order, string folder, HttpClient server, HttpClient direct, Action<string> note, CancellationToken ct)
    {
        if (Free(folder) is { } free && free < order.Files.Sum(f => f.Size) + 200L * 1024 * 1024)
            return $"Zu wenig Platz auf dem Gerät: Das Paket braucht {Size(order.Files.Sum(f => f.Size))}, frei sind {Size(free)}.";
        foreach (var file in order.Files)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            note($"[hinweis] Lädt „{file.Name}“ ({Size(file.Size)}) …");
            var target = Path.Combine(folder, file.Name);
            var from = "von Bastion";
            if (file.Url is { } url && await DirectAsync(direct, url, file, target, ct)) from = "direkt vom Speicherort";
            else if (await FromServerAsync(server, order, file, target, note, ct) is { } problem)
            {
                logger.LogWarning("Eigenes Paket {Name}: „{File}“ nicht geladen: {Problem}", order.Name, file.Name, problem);
                return problem;
            }
            logger.LogInformation("Eigenes Paket {Name}: „{File}“ {From} geladen und geprüft, {Size}, {Seconds:0} s", order.Name, file.Name, from, Size(file.Size), clock.Elapsed.TotalSeconds);
        }
        return null;
    }

    private async Task<bool> DirectAsync(HttpClient http, string url, OwnPackageFile file, string target, CancellationToken ct)
    {
        try
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme is not ("https" or "http")) return false;
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            await Platform.Download.SaveAsync(http, request, target, TimeSpan.FromHours(6), ct);
            if (await MatchesAsync(target, file.Sha256, ct)) return true;
            logger.LogWarning("Eigenes Paket: „{File}“ vom Speicherort passt nicht zur Prüfsumme, es geht über Bastion weiter", file.Name);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException)
        {
            // Der Link steht nicht im Log, wer ihn kennt, kann die Datei laden.
            logger.LogWarning("Eigenes Paket: „{File}“ kam nicht direkt vom Speicherort ({Problem}), es geht über Bastion weiter", file.Name, ex is HttpRequestException { StatusCode: { } code } ? $"Antwort {(int)code}" : ex.GetType().Name);
        }
        return false;
    }

    private async Task<string?> FromServerAsync(HttpClient http, OwnPackageOrder order, OwnPackageFile file, string target, Action<string> note, CancellationToken ct)
    {
        var path = string.Format(System.Globalization.CultureInfo.InvariantCulture, OwnPackaging.DownloadPathFormat, order.Job, file.Sha256);
        var (waited, errors, wrong, told) = (TimeSpan.Zero, 0, 0, "");
        File.Delete(target);
        while (true)
        {
            string problem;
            TimeSpan pause;
            try
            {
                var have = File.Exists(target) ? new FileInfo(target).Length : 0;
                if (have > file.Size) { File.Delete(target); have = 0; }
                if (have < file.Size || file.Size == 0)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, path);
                    if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    limit.CancelAfter(TimeSpan.FromMinutes(2));
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
                    if (!response.IsSuccessStatusCode)
                    {
                        var text = await TextAsync(response, limit.Token);
                        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return NotLoaded + "Bastion kennt diesen Auftrag nicht mehr.";
                        // Der Server sagt selbst, wann es sich wieder lohnt.
                        if (response.StatusCode == HttpStatusCode.ServiceUnavailable && response.Headers.RetryAfter?.Delta is { } later) (problem, pause) = (text ?? "Der Server ist beschäftigt.", Clamp(later));
                        else
                        {
                            problem = text ?? $"Der Server antwortet mit {(int)response.StatusCode}.";
                            if (++errors >= MaxServerErrors) return NotLoaded + problem;
                            pause = TimeSpan.FromSeconds(20 * errors);
                        }
                        goto next;
                    }
                    await SaveAsync(response, target, response.StatusCode == HttpStatusCode.PartialContent ? have : 0, ct);
                }
                if (new FileInfo(target).Length == file.Size && await MatchesAsync(target, file.Sha256, ct)) return null;
                File.Delete(target);
                if (++wrong >= 2) return $"„{file.Name}“ passt nicht zur Unterschrift von Bastion. Vielleicht verändert ein Virenscanner oder ein Proxy die Datei unterwegs.";
                (problem, pause) = ("Die Datei kam beschädigt an.", TimeSpan.FromSeconds(5));
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                if (ex is IOException && Free(target) < 10 * 1024 * 1024) return "Zu wenig Platz auf dem Gerät, die Festplatte ist voll.";
                (problem, pause) = (ex is OperationCanceledException ? "Der Server antwortet nicht." : ex.Message, Clamp(TimeSpan.FromSeconds(Math.Min(300, 10 + waited.TotalSeconds / 2))));
            }
        next:
            if (waited >= Patience) return NotLoaded + problem;
            if (told != problem) note($"[hinweis] {told = problem} Neuer Versuch folgt.");
            logger.LogInformation("Eigenes Paket {Name}: „{File}“ noch nicht geladen ({Problem}), neuer Versuch in {Seconds:0} s", order.Name, file.Name, problem, pause.TotalSeconds);
            await Wait(pause);
            waited += pause;
        }
    }

    private static TimeSpan Clamp(TimeSpan time) => TimeSpan.FromSeconds(Math.Clamp(time.TotalSeconds, 5, 300));

    /// <summary>Hängt an, was schon da ist, und bricht ab, wenn zu lange nichts ankommt.</summary>
    private static async Task SaveAsync(HttpResponseMessage response, string target, long from, CancellationToken ct)
    {
        await using var file = new FileStream(target, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        file.SetLength(from);
        file.Position = from;
        await using var body = await response.Content.ReadAsStreamAsync(ct);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var buffer = new byte[1 << 17];
        while (true)
        {
            idle.CancelAfter(Platform.Download.Stall);
            var read = await body.ReadAsync(buffer, idle.Token);
            if (read == 0) return;
            await file.WriteAsync(buffer.AsMemory(0, read), ct);
        }
    }

    private static async Task<string?> TextAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.Content.Headers.ContentType?.MediaType != "text/plain") return null;
        var text = CleanText.Of(await response.Content.ReadAsStringAsync(ct))?.Trim();
        return string.IsNullOrEmpty(text) ? null : text.Length > 500 ? text[..500] : text;
    }

    private static async Task<bool> MatchesAsync(string file, string sha256, CancellationToken ct)
    {
        await using var stream = File.OpenRead(file);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).Equals(sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static long? Free(string path)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    internal static string Size(long bytes) => bytes < 1024 * 1024 ? $"{Math.Max(1, bytes / 1024)} KB" : bytes < 1024L * 1024 * 1024 ? $"{bytes / 1024 / 1024} MB" : $"{Platform.GermanNumbers.Text(bytes / 1024d / 1024 / 1024, "0.0")} GB";
}
