using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Users;

/// <summary>Arten von Sitzungen im Reiter „Zeiten“ (ab 0.70.3).</summary>
public static class WorkTypes
{
    public const string Remote = "remote", Background = "background", Shell = "shell", Files = "files", Registry = "registry", Events = "events", Ssh = "ssh", Rdp = "rdp", Vpn = "vpn",
        Connect = "connect", Url = "url", Console = "console", RustDesk = "rustdesk";

    public static readonly (string Key, string Label, string Color)[] All =
    [
        (Remote, "Fernwartung", "b"), (Background, "Hintergrundmodus", "v"), (Shell, "Terminal", "p"), (Files, "Dateibrowser", "g"), (Registry, "Registrierungs-Editor", "o"), (Events, "Ereignisanzeige", "o"),
        (Ssh, "SSH", "c"), (Rdp, "RDP", "c"), (Vpn, "VPN", "c"), (Url, "URL im Agentennetz", "c"), (Console, "Proxmox-Konsole", "p"), (RustDesk, "RustDesk", "s"), (Connect, "SSH, RDP oder VPN", "c"),
    ];

    public static string Label(string type) => All.FirstOrDefault(t => t.Key == type).Label ?? type;
    public static string Color(string type) => All.FirstOrDefault(t => t.Key == type).Color ?? "s";

    /// <param name="mode">Bei „net“ der Modus aus <see cref="ConnectModes"/>.</param>
    public static string? Of(string kind, string? option, string? mode) => kind switch
    {
        RemoteChannelKinds.Files when option == RemoteSession.UploadOnly => null,
        RemoteChannelKinds.Files => Files,
        RemoteChannelKinds.Shell when option?.StartsWith("pct:", StringComparison.Ordinal) == true => Console,
        RemoteChannelKinds.Shell => Shell,
        RemoteChannelKinds.Console => Console,
        RemoteChannelKinds.Tunnel => Url,
        RemoteChannelKinds.Net => mode switch { ConnectModes.Ssh => Ssh, ConnectModes.Rdp => Rdp, null => Connect, _ => Vpn },
        RemoteSession.BackgroundKind => Background,
        RemoteSession.SshKind => Ssh,
        RemoteSession.DesktopKind => Remote,
        _ => null,
    };
}

/// <summary>
/// Schreibt mit, wie lange Fernwartung, Terminal und andere Werkzeuge offen sind (ab 0.70.3).
/// Offene Sitzungen bekommen jede halbe Minute ein Lebenszeichen, damit nach einem Absturz des Servers nichts ewig läuft.
/// </summary>
public sealed class WorkTimes(IServiceScopeFactory scopes, TimeProvider time, ILogger<WorkTimes> logger) : BackgroundService
{
    internal static readonly TimeSpan Beat = TimeSpan.FromSeconds(30);
    /// <summary>So lange darf ein Fenster schweigen. Browser wecken verdeckte Tabs nur einmal je Minute.</summary>
    internal static readonly TimeSpan Silence = TimeSpan.FromMinutes(2.5);

    private sealed class Open(Guid? userId, bool window, DateTimeOffset seen) { public Guid? UserId => userId; public bool Window => window; public DateTimeOffset Seen = seen; }
    private readonly ConcurrentDictionary<Guid, Open> _open = new();

    /// <summary>Beide Seiten einer Sitzung sind da.</summary>
    internal async Task BeginAsync(RemoteSession session)
    {
        if (WorkTypes.Of(session.Kind, session.Option, session.Mode) is not { } type || !session.TryClaimWork()) return;
        await StartAsync(session.Id, type, session.AgentId, session.DeviceName, session.UserId, session.RequestedBy, window: false, session.CreatedUtc);
        // Ging die Sitzung während des Speicherns schon zu Ende, hat EndAsync sie noch nicht gekannt.
        if (session.Ended.IsCancellationRequested) await EndAsync(session.Id);
    }

    /// <summary>Ein Fenster ohne eigene Verbindung, das sich selbst meldet (Registrierung, Ereignisanzeige).</summary>
    public async Task<Guid> OpenWindowAsync(string type, AgentEntity agent, Guid? userId, string userName)
    {
        var id = Guid.NewGuid();
        await StartAsync(id, type, agent.Id, agent.Hostname, userId, userName, window: true, time.GetUtcNow());
        return id;
    }

    /// <summary>Bastion sieht nur den Start (RustDesk).</summary>
    public Task NoteAsync(string type, AgentEntity agent, Guid? userId, string userName) => SaveAsync(Guid.NewGuid(), type, agent.Id, agent.Hostname, userId, userName, time.GetUtcNow(), unknown: true);

    private async Task StartAsync(Guid id, string type, Guid agentId, string device, Guid? userId, string userName, bool window, DateTimeOffset start)
    {
        if (await SaveAsync(id, type, agentId, device, userId, userName, start, unknown: false)) _open[id] = new(userId, window, time.GetUtcNow());
    }

    private async Task<bool> SaveAsync(Guid id, string type, Guid agentId, string device, Guid? userId, string userName, DateTimeOffset start, bool unknown)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var customer = await db.Agents.Where(a => a.Id == agentId && a.Site != null).Select(a => new { a.Site!.CustomerId, a.Site.Customer!.Name }).FirstOrDefaultAsync();
            db.WorkTimes.Add(new WorkTimeEntity
            {
                Id = id, Type = type, AgentId = agentId, DeviceName = Clip(device, 300), CustomerId = customer?.CustomerId, CustomerName = Clip(customer?.Name ?? "", 200),
                UserId = userId, UserName = Clip(userName, 64), StartUtc = start, SeenUtc = time.GetUtcNow(), Unknown = unknown,
            });
            await db.SaveChangesAsync();
            return true;
        }
        // Die Zeiten sind eine Zugabe: Klappt das Mitschreiben nicht, läuft die Fernwartung trotzdem.
        catch (Exception ex) { logger.LogWarning(ex, "Sitzungszeit nicht gespeichert"); return false; }
        static string Clip(string s, int n) => s.Length > n ? s[..n] : s;
    }

    public async Task EndAsync(Guid id)
    {
        if (_open.TryRemove(id, out var open)) await CloseAsync([id], open.Window ? open.Seen : time.GetUtcNow());
    }

    private async Task CloseAsync(Guid[] ids, DateTimeOffset end)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<BastionDbContext>().WorkTimes.Where(w => ids.Contains(w.Id) && w.EndUtc == null).ExecuteUpdateAsync(u => u.SetProperty(w => w.EndUtc, end).SetProperty(w => w.SeenUtc, end));
        }
        catch (Exception ex) { logger.LogWarning(ex, "Ende der Sitzungszeit nicht gespeichert"); }
    }

    /// <summary>Lebenszeichen eines Fensters. false = unbekannt, das Fenster muss sich neu anmelden.</summary>
    internal async Task<bool> SignAsync(Guid id, Guid? userId, bool bye)
    {
        if (!_open.TryGetValue(id, out var open) || !open.Window || open.UserId != userId) return false;
        open.Seen = time.GetUtcNow();
        if (bye) await EndAsync(id);
        return true;
    }

    internal async Task BeatAsync()
    {
        var now = time.GetUtcNow();
        foreach (var (id, open) in _open) if (open.Window && now - open.Seen > Silence) await EndAsync(id);
        var ids = _open.Keys.ToArray();
        if (ids.Length == 0) return;
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<BastionDbContext>().WorkTimes.Where(w => ids.Contains(w.Id) && w.EndUtc == null).ExecuteUpdateAsync(u => u.SetProperty(w => w.SeenUtc, now));
    }

    /// <summary>Beim Start des Servers läuft nichts mehr, was vorher offen war.</summary>
    public static Task<int> CloseLeftoversAsync(BastionDbContext db) => db.WorkTimes.Where(w => w.EndUtc == null && !w.Unknown).ExecuteUpdateAsync(u => u.SetProperty(w => w.EndUtc, w => w.SeenUtc));

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(Beat, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
                try { await BeatAsync(); }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Lebenszeichen der Sitzungszeiten fehlgeschlagen"); }
        }
        catch (OperationCanceledException) { }
    }

    private sealed record Sign(Guid Id, bool Bye);

    /// <summary>sendBeacon kann keinen eigenen Kopf mitschicken, deshalb zählt die Herkunft der Anfrage.</summary>
    public static void Map(IEndpointRouteBuilder app) => app.MapPost("/api/worktime", async (HttpContext http, WorkTimes times) =>
    {
        if (!RelayEndpoints.IsSameOrigin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (http.Request.ContentLength is not (> 0 and <= 200)) return Results.BadRequest();
        Sign? sign;
        try { sign = await JsonSerializer.DeserializeAsync<Sign>(http.Request.Body, JsonSerializerOptions.Web, http.RequestAborted); }
        catch (JsonException) { return Results.BadRequest(); }
        return sign is not null && await times.SignAsync(sign.Id, UserAccess.GetUserId(http.User), sign.Bye) ? Results.NoContent() : Results.NotFound();
    }).RequireAuthorization();
}
