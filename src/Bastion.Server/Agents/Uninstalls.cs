using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Server.Auth;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>Warum eine Deinstallation nicht geklappt hat, gespeichert als JSON am Gerät.</summary>
/// <param name="Reason"><see cref="Reported"/>, <see cref="Silent"/> oder <see cref="Alive"/>.</param>
/// <param name="AtRestart">Windows löscht den Rest beim nächsten Neustart.</param>
public sealed record UninstallFailure(string Reason, IReadOnlyList<UninstallLeftDto>? Left = null, int? Code = null, string? Log = null, bool AtRestart = false)
{
    /// <summary>Das Gerät hat gemeldet, was schiefging.</summary>
    public const string Reported = "reported";
    /// <summary>Vom Gerät kam keine Antwort mehr.</summary>
    public const string Silent = "silent";
    /// <summary>Der Agent läuft trotz Auftrag weiter.</summary>
    public const string Alive = "alive";
    private const int MaxLeft = 20, MaxDetail = 500, MaxLog = 20_000;

    public static UninstallFailure? Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<UninstallFailure>(json) is { Reason: not null } failure ? failure : null; }
        catch (JsonException) { return null; }
    }

    public string ToJson() => JsonSerializer.Serialize(this);

    public static UninstallFailure From(UninstallReportDto report)
    {
        return new(Reported, Clean(report.Left), report.Code, Tail(CleanText.Of(report.Log)), report.AtRestart);
    }

    /// <summary>
    /// Der Agent selbst ist weg und kommt nicht wieder: Kein Dienst startet ihn mehr, nur Dateien oder ein Zusatzprogramm sind geblieben.
    /// Ein neuer Auftrag käme nie an, deshalb hält so ein Gerät auch das Löschen seines Kunden nicht auf.
    /// </summary>
    [JsonIgnore] public bool Gone => Reason == Reported && Left is { Count: > 0 } left && left.All(l => l.Kind is UninstallLeft.Other or UninstallLeft.Data or UninstallLeft.Program);

    /// <summary>Ob vom Agent dieses Geräts nur noch ein Rest übrig ist, siehe <see cref="Gone"/>.</summary>
    public static bool IsGone(AgentEntity agent) => agent.UninstallFailedUtc is not null && Parse(agent.UninstallFailureJson)?.Gone == true;

    /// <summary>Nur bekannte Arten, ohne Nullzeichen und in Grenzen. Die Angaben kommen vom Gerät.</summary>
    internal static List<UninstallLeftDto> Clean(IReadOnlyList<UninstallLeftDto>? left)
        => [.. (left ?? []).Where(l => l?.Kind is UninstallLeft.Service or UninstallLeft.Process or UninstallLeft.Program or UninstallLeft.Data or UninstallLeft.Start or UninstallLeft.Other).Take(MaxLeft)
            .Select(l => l with { Detail = CleanText.Of(l.Detail)?.Trim() is { Length: > 0 } text ? AgentHub.Clip(text, MaxDetail) : null })];

    /// <summary>Am Ende steht, woran es lag.</summary>
    private static string? Tail(string? log) => log?.Trim() is not { Length: > 0 } text ? null : text.Length <= MaxLog ? text : "…" + text[^MaxLog..];

    [JsonIgnore] public string Label => Gone ? "Agent weg, Rest geblieben" : Reason == Silent ? "Deinstallation nicht bestätigt" : "Deinstallation fehlgeschlagen";

    [JsonIgnore] public string Summary => Reason switch
    {
        Silent => "Das Gerät hat nicht bestätigt, dass der Agent weg ist. Vielleicht wurde es dabei ausgeschaltet oder hatte keine Verbindung.",
        Alive => "Der Agent läuft auf dem Gerät weiter, obwohl er sich deinstallieren sollte.",
        _ when Gone => "Der Agent ist weg, aber nicht alles ließ sich entfernen.",
        _ => "Der Agent ließ sich nicht vollständig entfernen.",
    };

    /// <summary>Was man jetzt tun kann.</summary>
    [JsonIgnore] public string Advice => Reason switch
    {
        Silent => "Meldet sich das Gerät wieder, versucht Bastion es von selbst noch einmal. Bestätigt es sich später doch noch, verschwindet der Eintrag.",
        _ when Gone && AtRestart => "Den Rest löscht Windows beim nächsten Neustart des Geräts. Hier ist nichts mehr zu tun, du kannst den Eintrag löschen.",
        _ when Gone && Left!.All(l => l.Kind == UninstallLeft.Other) => "Entferne den Rest am Gerät von Hand und lösche dann den Eintrag.",
        _ when Gone => "Ohne Dienst startet der Agent nicht mehr. Du kannst den Eintrag löschen und den Ordner am Gerät von Hand entfernen, am besten nach einem Neustart.",
        _ => "Starte das Gerät neu und versuch es noch einmal. Meldet es sich nicht mehr, deinstalliere den Agent am Gerät von Hand.",
    };

    [JsonIgnore] public IEnumerable<string> Causes => (Left ?? []).Select(Text).Distinct();

    public static string Text(UninstallLeftDto left) => (left.Kind, left.Detail) switch
    {
        (UninstallLeft.Service, null) => "Der Dienst des Agents ist noch eingetragen.",
        (UninstallLeft.Service, var name) => $"Der Dienst ist noch eingetragen: {name}",
        (UninstallLeft.Process, _) => "Der Agent läuft noch und ließ sich nicht beenden.",
        (UninstallLeft.Program, null) => "Der Programmordner ist noch da.",
        (UninstallLeft.Program, var path) => InUse(path) ? $"Der Programmordner ist noch da, vermutlich benutzt ihn gerade ein Programm: {path}" : $"Der Programmordner ist noch da: {path}",
        (UninstallLeft.Data, null) => "Der Datenordner ist noch da.",
        (UninstallLeft.Data, var path) => InUse(path) ? $"Der Datenordner ist noch da, vermutlich benutzt ihn gerade ein Programm: {path}" : $"Der Datenordner ist noch da: {path}",
        (UninstallLeft.Start, null) => "Die Deinstallation ließ sich nicht starten.",
        (UninstallLeft.Start, var reason) => $"Die Deinstallation ließ sich nicht starten: {reason}",
        (_, null) => "Ein Zusatzprogramm ließ sich nicht entfernen.",
        (_, var text) => text,
    };

    /// <summary>Nur Windows löscht keine Dateien, die ein Programm offen hat.</summary>
    private static bool InUse(string path) => path.Contains('\\');

    /// <summary>Alles in einem Text, für den Activity Feed.</summary>
    [JsonIgnore] public string Sentence => string.Join(" · ", new[] { Summary }.Concat(Causes).Concat(Code is { } code and not 0 ? [$"Code {code}"] : []));
}

/// <summary>Wie weit das Entfernen eines Geräts mit Deinstallation ist (ab 0.98.0).</summary>
/// <param name="Key">waiting = wartet, bis sich das Gerät meldet, running = der Agent deinstalliert sich, failed = nicht geklappt.</param>
/// <param name="Gone">Der Agent ist weg, nur ein Rest ist geblieben (<see cref="UninstallFailure.Gone"/>).</param>
public sealed record RemovalState(string Key, string Label, string? Tip = null, bool Gone = false)
{
    public const string Waiting = "waiting", Running = "running", Failed = "failed";

    /// <summary>null, wenn das Gerät nicht entfernt werden soll.</summary>
    public static RemovalState? Of(AgentEntity a)
    {
        if (a.RemovalRequestedUtc is null) return null;
        if (a.UninstallFailedUtc is not null) return UninstallFailure.Parse(a.UninstallFailureJson) is { } failure ? new(Failed, failure.Label, failure.Summary, failure.Gone) : new(Failed, "Deinstallation fehlgeschlagen");
        return a.UninstallStartedUtc is not null ? new(Running, "Wird deinstalliert", "Das Gerät verschwindet, sobald es bestätigt hat, dass der Agent weg ist.")
            : new(Waiting, "Wird entfernt", "Der Agent deinstalliert sich, sobald sich das Gerät meldet.");
    }

    /// <summary>Danach löscht Bastion nur noch den Eintrag. Die Frist zählt ab dem letzten Lebenszeichen der Deinstallation.</summary>
    public static DateTimeOffset? Deadline(AgentEntity a, TimeSpan grace)
        => a.RemovalRequestedUtc is not { } requested ? null : (a.UninstallStartedUtc > requested ? a.UninstallStartedUtc.Value : requested) + grace;
}

/// <summary>
/// Entfernen mit Deinstallation (ab 0.98.0): Das Gerät bleibt stehen, bis es bestätigt, dass der Agent wirklich weg ist. Agents vor 0.95.0
/// bestätigen nur den Auftrag, bei ihnen verschwindet das Gerät wie bisher sofort (<see cref="AgentHub.ConfirmUninstall"/>).
/// </summary>
public sealed class Uninstalls(BastionDbContext db, AgentConnectionTracker tracker, IHubContext<AgentHub, IAgentHubClient> hub, AuditLog audit, TimeProvider time, ILogger<Uninstalls> logger)
{
    /// <summary>So oft versucht es Bastion von selbst, wenn sich das Gerät trotz Auftrag wieder meldet.</summary>
    public const int MaxTries = 3;
    /// <summary>So lange darf eine Deinstallation dauern. Das Skript selbst braucht höchstens etwa zehn Minuten, etwa wenn RustDesk mit entfernt wird.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromMinutes(20);

    /// <summary>Merkt das Gerät zum Entfernen vor und schickt den Auftrag, wenn es online ist. Auch für „Erneut versuchen“.</summary>
    /// <returns>true, wenn der Auftrag gleich hinausging.</returns>
    public async Task<bool> RequestAsync(AgentEntity agent, CancellationToken ct)
    {
        if (RemovalState.Of(agent)?.Key == RemovalState.Running) return tracker.IsConnected(agent.Id); // schon dabei
        var now = time.GetUtcNow();
        var again = agent.UninstallFailedUtc is not null;
        await db.Agents.Where(a => a.Id == agent.Id).ExecuteUpdateAsync(s => s
            .SetProperty(a => a.RemovalRequestedUtc, a => again ? now : a.RemovalRequestedUtc ?? now)
            .SetProperty(a => a.UninstallStartedUtc, (DateTimeOffset?)null).SetProperty(a => a.UninstallTries, 0)
            .SetProperty(a => a.UninstallFailedUtc, (DateTimeOffset?)null).SetProperty(a => a.UninstallFailureJson, (string?)null), ct);
        if (!tracker.IsConnected(agent.Id)) return false;
        await hub.Clients.Group(AgentHub.GroupFor(agent.Id)).Uninstall();
        return true;
    }

    /// <summary>Bricht das Entfernen ab. Hat der Agent schon angefangen, geht das nicht mehr.</summary>
    /// <returns>Grund, warum es nicht geht, sonst null.</returns>
    public async Task<string?> CancelAsync(AgentEntity agent, CancellationToken ct)
    {
        var done = await db.Agents.Where(a => a.Id == agent.Id && (a.UninstallStartedUtc == null || a.UninstallFailedUtc != null)).ExecuteUpdateAsync(s => s
            .SetProperty(a => a.RemovalRequestedUtc, (DateTimeOffset?)null).SetProperty(a => a.UninstallTicketHash, (byte[]?)null)
            .SetProperty(a => a.UninstallStartedUtc, (DateTimeOffset?)null).SetProperty(a => a.UninstallTries, 0)
            .SetProperty(a => a.UninstallFailedUtc, (DateTimeOffset?)null).SetProperty(a => a.UninstallFailureJson, (string?)null), ct);
        return done > 0 ? null : "Der Agent deinstalliert sich gerade, das lässt sich nicht mehr abbrechen.";
    }

    /// <summary>Das Gerät hat sich verbunden, obwohl es entfernt werden soll: War es offline, geht es jetzt los, sonst ist der letzte Versuch gescheitert.</summary>
    /// <returns>true, wenn der Agent den Auftrag bekommen soll.</returns>
    public async Task<bool> ConnectedAsync(Guid id)
    {
        if (await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id && a.RemovalRequestedUtc != null) is not { } agent) return false;
        if (agent.UninstallTries < MaxTries)
        {
            logger.LogInformation("Agent {AgentId} ist zum Entfernen vorgemerkt, sende Deinstallationsauftrag (Versuch {Try})", id, agent.UninstallTries + 1);
            return true;
        }
        if (agent.UninstallFailedUtc is null || UninstallFailure.Parse(agent.UninstallFailureJson)?.Reason == UninstallFailure.Silent) await FailAsync(agent, new(UninstallFailure.Alive));
        return false;
    }

    /// <summary>Der Agent fängt an und bekommt dafür einen einmaligen Beleg. Ein früherer gilt damit nicht mehr.</summary>
    public async Task<UninstallTicketDto?> StartAsync(Guid id)
    {
        var ticket = SecretHasher.NewSecret();
        var (hash, now) = (SecretHasher.Hash(ticket), time.GetUtcNow());
        var started = await db.Agents.Where(a => a.Id == id && a.RemovalRequestedUtc != null).ExecuteUpdateAsync(s => s
            .SetProperty(a => a.UninstallStartedUtc, now).SetProperty(a => a.UninstallTicketHash, hash).SetProperty(a => a.UninstallTries, a => a.UninstallTries + 1)
            .SetProperty(a => a.UninstallFailedUtc, (DateTimeOffset?)null).SetProperty(a => a.UninstallFailureJson, (string?)null));
        if (started == 0)
        {
            logger.LogInformation("Agent {AgentId} fragt nach der Deinstallation, das Entfernen ist aber nicht mehr angefordert", id);
            return null;
        }
        logger.LogInformation("Agent {AgentId} deinstalliert sich, warte auf die Bestätigung", id);
        return new(ticket);
    }

    /// <summary>Ergebnis vom Gerät. Bei Erfolg verschwindet es.</summary>
    /// <returns>false, wenn der Beleg nicht gilt.</returns>
    public async Task<bool> ReportAsync(UninstallReportDto report)
    {
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == report.AgentId && a.RemovalRequestedUtc != null && a.UninstallTicketHash != null);
        if (agent is null || string.IsNullOrEmpty(report.Ticket) || !SecretHasher.Verify(report.Ticket, agent.UninstallTicketHash!)) return false;
        var hash = agent.UninstallTicketHash;
        if (!report.Ok) return await FailAsync(agent, UninstallFailure.From(report));
        if (await db.Agents.Where(a => a.Id == agent.Id && a.UninstallTicketHash == hash).ExecuteDeleteAsync() == 0) return false;
        var left = LeftOver(report);
        tracker.Abort(agent.Id); // lief er nicht als Dienst, steht die Verbindung noch
        logger.LogInformation("Agent {AgentId} ist deinstalliert, Gerät entfernt. {Left}", agent.Id, AuditLog.OneLine(left));
        await audit.WriteAsAsync(null, AuditLog.AgentActor, "device.uninstalled", agent, left);
        return true;
    }

    /// <summary>Was nach einer geglückten Deinstallation noch erwähnt werden soll.</summary>
    internal static string LeftOver(UninstallReportDto report)
        => string.Join(" · ", UninstallFailure.Clean(report.Left).Select(l => l is { Kind: UninstallLeft.Service, Detail: { } name } ? $"Der Dienst {name} verschwindet mit dem nächsten Neustart des Geräts." : UninstallFailure.Text(l)));

    /// <summary>Wer angefangen und sich nicht mehr gemeldet hat, bleibt nicht ewig auf „Wird deinstalliert“.</summary>
    public async Task<int> ExpireAsync(ConcurrentDictionary<Guid, DateTimeOffset> ignoring, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var limit = now - Patience;
        var failed = 0;
        foreach (var agent in await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc != null && a.UninstallFailedUtc == null && a.UninstallStartedUtc < limit).ToListAsync(ct))
            if (await FailAsync(agent, new(tracker.IsConnected(agent.Id) ? UninstallFailure.Alive : UninstallFailure.Silent))) failed++;

        // Verbunden, aber der Agent reagiert nicht auf den Auftrag.
        var waiting = await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc != null && a.UninstallFailedUtc == null && a.UninstallStartedUtc == null).ToListAsync(ct);
        var here = waiting.Where(a => tracker.IsConnected(a.Id)).ToList();
        foreach (var id in ignoring.Keys.Except(here.Select(a => a.Id))) ignoring.TryRemove(id, out _);
        foreach (var agent in here.Where(a => ignoring.GetOrAdd(a.Id, now) < limit))
            if (await FailAsync(agent, new(UninstallFailure.Alive))) { ignoring.TryRemove(agent.Id, out _); failed++; }
        return failed;
    }

    private async Task<bool> FailAsync(AgentEntity agent, UninstallFailure failure)
    {
        var (now, json, hash, started) = (time.GetUtcNow(), failure.ToJson(), agent.UninstallTicketHash, agent.UninstallStartedUtc);
        // Nach einem gemeldeten Fehler ist der Beleg verbraucht. Blieb die Antwort nur aus, kann sie noch kommen.
        var used = failure.Reason == UninstallFailure.Reported;
        var updated = await db.Agents.Where(a => a.Id == agent.Id && a.RemovalRequestedUtc != null && a.UninstallTicketHash == hash && a.UninstallStartedUtc == started).ExecuteUpdateAsync(s => s
            .SetProperty(a => a.UninstallFailedUtc, now).SetProperty(a => a.UninstallFailureJson, json).SetProperty(a => a.UninstallTicketHash, a => used ? null : a.UninstallTicketHash));
        if (updated == 0) return false;
        logger.LogWarning("Deinstallation von {Host} ({AgentId}) nicht abgeschlossen: {Reason}", agent.Hostname, agent.Id, AuditLog.OneLine(failure.Sentence));
        if (failure.Log is { } log) logger.LogInformation("Ausgabe der Deinstallation von {AgentId}: {Log}", agent.Id, AuditLog.OneLine(log));
        await audit.WriteAsAsync(null, failure.Reason == UninstallFailure.Reported ? AuditLog.AgentActor : AuditLog.SystemActor, "device.uninstall.failed", agent, error: failure.Sentence);
        return true;
    }

    public static async Task<IResult> ReportEndpoint(UninstallReportDto report, HttpContext http, Uninstalls uninstalls, RemovedAgents removed, PlaceDeletion places, ILogger<Uninstalls> logger)
    {
        if (await uninstalls.ReportAsync(report))
        {
            // War es das letzte Gerät eines Kunden oder Standorts, der gelöscht wird? Ein Rest ohne Agent zählt dabei nicht.
            await places.FinishAsync(CancellationToken.None);
            return Results.NoContent();
        }
        if (await removed.ReportAsync(report)) return Results.NoContent();
        logger.LogWarning("Ergebnis einer Deinstallation ohne gültigen Beleg von {Ip} für {AgentId}", http.Connection.RemoteIpAddress, report.AgentId);
        return Results.NotFound();
    }
}

/// <summary>Sieht jede Minute nach, ob eine Deinstallation hängen geblieben ist.</summary>
public sealed class UninstallWatch(IServiceScopeFactory scopes, TimeProvider time, ILogger<UninstallWatch> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _ignoring = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<Uninstalls>().ExpireAsync(_ignoring, stoppingToken);
                await scope.ServiceProvider.GetRequiredService<PlaceDeletion>().FinishAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Laufende Deinstallationen nicht geprüft"); }
        }
    }
}
