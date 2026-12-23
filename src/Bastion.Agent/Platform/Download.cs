namespace Bastion.Agent.Platform;

/// <summary>
/// Downloads mit Zeitlimit (ab 0.72.0). <see cref="HttpClient.Timeout"/> gilt nur bis zu den Kopfzeilen: Reißt die Verbindung danach ohne Abschied ab,
/// etwa weil ein Notebook in den Ruhezustand geht, wartete das Kopieren sonst für immer.
/// </summary>
public static class Download
{
    /// <summary>So lange darf nichts ankommen.</summary>
    internal static readonly TimeSpan Stall = TimeSpan.FromSeconds(60);

    /// <summary>Speichert die Antwort in <paramref name="target"/> und liefert die Größe.</summary>
    /// <exception cref="TimeoutException">Es kam zu lange nichts an, oder es dauert insgesamt länger als <paramref name="total"/>.</exception>
    public static async Task<long> SaveAsync(HttpClient http, HttpRequestMessage request, string target, TimeSpan total, CancellationToken ct, TimeSpan? stall = null)
    {
        var pause = stall ?? Stall;
        using var all = CancellationTokenSource.CreateLinkedTokenSource(ct);
        all.CancelAfter(total);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(all.Token);
        long bytes = 0;
        try
        {
            idle.CancelAfter(pause);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token);
            response.EnsureSuccessStatusCode();
            await using var file = File.Create(target);
            await using var body = await response.Content.ReadAsStreamAsync(idle.Token);
            var buffer = new byte[81920];
            while (true)
            {
                idle.CancelAfter(pause);
                var read = await body.ReadAsync(buffer, idle.Token);
                if (read == 0) return bytes;
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
                bytes += read;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(all.IsCancellationRequested ? $"Der Download war nach {total.TotalMinutes:0} Minuten nicht fertig."
                : $"Der Download kam {pause.TotalSeconds:0} Sekunden lang nicht voran ({bytes / 1024} KB geladen). Vermutlich ist die Verbindung abgerissen.");
        }
    }
}
