using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.RustDesk;

/// <summary>Sucht beim Hersteller nach neuen RustDesk-Versionen und verteilt sie, von selbst oder auf Knopfdruck (ab 0.64.0).</summary>
public sealed class RustDeskUpdates(
    IServiceScopeFactory scopes, IHttpClientFactory http, RustDeskVersions versions, RustDeskService rustDesk, IOptions<BastionOptions> options, ILogger<RustDeskUpdates> logger) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromMinutes(15), Interval = TimeSpan.FromHours(6);
    private readonly SemaphoreSlim _busy = new(1, 1);

    public string? LastError { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(3), ct);
            using var timer = new PeriodicTimer(Tick);
            do
            {
                try { await RunAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { logger.LogWarning("RustDesk-Updates: {Message}", ex.Message); }
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var now = DateTimeOffset.UtcNow;
        // Wer RustDesk nicht benutzt, fragt auch nicht danach.
        if (!rustDesk.Global.Enabled && !await db.RustDeskDevices.AnyAsync(r => r.Own || r.Wanted, ct)) return;
        if (versions.State.CheckedUtc is not { } last || now - last >= Interval) await CheckAsync(db, ct);
        if (versions.State.IsDue(now)) await DistributeAsync(db, scope.ServiceProvider.GetRequiredService<AuditLog>(), byUser: false, ct);
    }

    /// <summary>Fragt GitHub nach dem neuesten Release. Fehler stehen danach in <see cref="LastError"/>.</summary>
    public async Task CheckAsync(BastionDbContext db, CancellationToken ct)
    {
        await _busy.WaitAsync(ct);
        try
        {
            using var client = http.CreateClient(AgentSource.HttpClientName);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            var latest = versions.State.Found;
            try
            {
                var release = await client.GetFromJsonAsync<RustDeskVersions.GitHubRelease>($"{options.Value.AgentSourceApi.TrimEnd('/')}/repos/rustdesk/rustdesk/releases/latest", limit.Token);
                latest = RustDeskVersions.Read(release ?? throw new InvalidDataException("GitHub hat nichts geantwortet."));
                LastError = null;
            }
            catch (InvalidDataException ex) { (latest, LastError) = (null, ex.Message); }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                LastError = $"RustDesk auf GitHub nicht abrufbar: {ex.Message}";
            }
            await versions.SaveAsync(db, versions.State with { Found = latest, CheckedUtc = DateTimeOffset.UtcNow }, ct);
        }
        finally { _busy.Release(); }
    }

    /// <summary>Gibt die gefundene Version an alle Geräte, auf denen Bastion RustDesk installiert hat. Liefert ihre Nummer oder null.</summary>
    public async Task<string?> DistributeAsync(BastionDbContext db, AuditLog audit, bool byUser, CancellationToken ct)
    {
        await _busy.WaitAsync(ct);
        try
        {
            if (versions.State.Found is not { } found) return null;
            await versions.SaveAsync(db, versions.State with { Active = found, Found = null }, ct);
            if (byUser) await audit.WriteAsync("rustdesk.version", null, $"Version {found.Version}", ct);
            else await audit.WriteAsAsync(null, "Bastion", "rustdesk.version", null, $"Version {found.Version}", ct);
            await rustDesk.PushAsync(db, db.Agents.Where(a => db.RustDeskDevices.Any(r => r.AgentId == a.Id && r.Own)), ct);
            return found.Version;
        }
        finally { _busy.Release(); }
    }
}
