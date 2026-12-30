using System.Collections.Concurrent;
using System.Security.Cryptography;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR.Client;

namespace Bastion.Agent.Interface;

/// <summary>Antwort an das Fenster für Frage und Meldung (<c>bastion-connect remote</c>), siehe src/Bastion.Connect/remote.go.</summary>
/// <param name="ShowDuration">Am Ende zeigen, wie lange es gedauert hat.</param>
public sealed record RemoteWindowState(RemoteQuestion? Ask, IReadOnlyList<RemoteVisit> Visits, string Company, string Color, string LogoId, bool ShowDuration = false);
/// <param name="Left">Restzeit in Millisekunden.</param>
public sealed record RemoteQuestion(Guid Id, string User, bool ViewOnly, int Left, int Total, bool Connect);
public sealed record RemoteVisit(Guid Id, string User, DateTimeOffset Since, bool ViewOnly, bool Recording = false, bool Locked = false, string Code = "");

/// <summary>
/// Fragt den Benutzer am Gerät, ob er eine Fernwartung erlaubt, und zeigt ihm, wer verbunden ist (ab 0.61.0). Ob gefragt wird,
/// gibt der Server vor. Durchgesetzt wird es hier: Vor der Zustimmung läuft keine Übertragung an.
/// </summary>
public sealed class RemoteVisitors(ActiveRemoteSessions active, Bastion.Agent.Channels.OwnComputer ownComputer, ILogger<RemoteVisitors> logger, TimeProvider? clock = null)
{
    /// <summary>Lädt der Techniker die Seite neu oder öffnet einen weiteren Monitor, wird nicht noch einmal gefragt.</summary>
    private static readonly TimeSpan Grace = TimeSpan.FromMinutes(1);
    /// <summary>So lange darf das eigene Fenster brauchen, bis es sich meldet. Danach fragt das System selbst.</summary>
    internal TimeSpan WindowWait { get; init; } = TimeSpan.FromSeconds(8);

    private sealed class Pending(ActiveRemoteSessions.Entry entry, ScreenUser who, DateTimeOffset until)
    {
        public ActiveRemoteSessions.Entry Entry => entry;
        public ScreenUser Who => who;
        public RemoteUserDto Rules => entry.Rules!;
        public DateTimeOffset Until = until;
        public volatile bool Seen;
        public readonly TaskCompletionSource<bool> Answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<Guid, Pending> _asking = new();
    private readonly ConcurrentDictionary<(string User, uint Key), DateTimeOffset> _allowed = new();
    /// <summary>Wann sich das Fenster eines Benutzers zuletzt gemeldet hat.</summary>
    private readonly ConcurrentDictionary<uint, DateTimeOffset> _windows = new();

    /// <summary>Wer am Bildschirm sitzt; für Tests austauschbar.</summary>
    internal Func<uint?, ScreenUser?> Who { get; init; } = ScreenUser.At;
    /// <summary>Frage des Betriebssystems, falls das eigene Fenster fehlt. null = ging nicht.</summary>
    internal Func<ScreenUser, string, TimeSpan, CancellationToken, Task<bool?>> AskPlain { get; init; } = PlainQuestion.AskAsync;
    internal Action<Guid, string, string>? Reported { get; init; }

    /// <summary>Kehrt mit null zurück, wenn verbunden werden darf, sonst mit dem Grund für den Techniker.</summary>
    public async Task<string?> AllowAsync(ActiveRemoteSessions.Entry entry, Func<string, Task> tell, CancellationToken ct)
    {
        if (entry.Rules is not { Ask: true } rules) return null;
        var who = Who(entry.Screen());
        if (who is null)
        {
            Report(entry, rules.Nobody ? RemoteAnswers.NobodyConnected : RemoteAnswers.NobodyDeclined, "");
            return rules.Nobody ? null : "Am Gerät ist niemand angemeldet, der die Fernwartung erlauben könnte.";
        }
        var key = (entry.User, who.Key);
        if (_allowed.TryGetValue(key, out var until) && _clock.GetUtcNow() < until) return null;

        var total = TimeSpan.FromSeconds(Math.Clamp(rules.Seconds, 5, 600));
        var pending = _asking[entry.Id] = new Pending(entry, who, _clock.GetUtcNow() + total);
        await tell($"Warte auf Zustimmung am Gerät. Ohne Antwort wird die Verbindung nach {total.TotalSeconds:0} Sekunden {(rules.ConnectAfter ? "aufgebaut" : "abgelehnt")}.");
        logger.LogInformation("Fernwartung {Session}: frage {Account}", entry.Id, who.Account);
        try
        {
            var answer = await WaitAsync(pending, total, ct);
            var result = answer switch
            {
                true => RemoteAnswers.Accepted, false => RemoteAnswers.Declined,
                _ when pending.Seen => rules.ConnectAfter ? RemoteAnswers.TimeoutConnected : RemoteAnswers.TimeoutDeclined,
                _ => RemoteAnswers.Failed, // Wer nichts gesehen hat, hat auch nicht geschwiegen.
            };
            Report(entry, result, who.Account);
            logger.LogInformation("Fernwartung {Session}: {Result}", entry.Id, result);
            if (result is RemoteAnswers.Accepted or RemoteAnswers.TimeoutConnected)
            {
                _allowed[key] = DateTimeOffset.MaxValue;
                return null;
            }
            return result switch
            {
                RemoteAnswers.Declined => "Der Benutzer am Gerät hat die Fernwartung abgelehnt.",
                RemoteAnswers.TimeoutDeclined => "Am Gerät hat niemand geantwortet, die Fernwartung wurde abgelehnt.",
                _ => "Die Frage ließ sich am Gerät nicht anzeigen, deshalb wurde die Fernwartung abgelehnt.",
            };
        }
        finally { _asking.TryRemove(entry.Id, out _); }
    }

    private async Task<bool?> WaitAsync(Pending pending, TimeSpan total, CancellationToken ct)
    {
        await Task.WhenAny(pending.Answer.Task, Task.Delay(WindowWait, _clock, ct));
        ct.ThrowIfCancellationRequested();
        if (!pending.Seen && !pending.Answer.Task.IsCompleted)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            pending.Until = _clock.GetUtcNow() + total;
            var plain = AskPlain(pending.Who, pending.Entry.User, total, stop.Token);
            var first = await Task.WhenAny(pending.Answer.Task, plain, Task.Delay(total, _clock, ct));
            if (first == plain && await plain is { } said) { pending.Seen = true; return said; }
            if (first != plain) pending.Seen = true;
            ct.ThrowIfCancellationRequested();
            // Das Betriebssystem kann nicht fragen. Vielleicht kommt das Fenster noch.
            if (first == plain) await Task.WhenAny(pending.Answer.Task, Task.Delay(WindowWait, _clock, ct));
            await stop.CancelAsync();
        }
        while (!pending.Answer.Task.IsCompleted && pending.Seen && pending.Until - _clock.GetUtcNow() is { Ticks: > 0 } left)
        {
            await Task.WhenAny(pending.Answer.Task, Task.Delay(left, _clock, ct));
            ct.ThrowIfCancellationRequested();
        }
        return pending.Answer.Task.IsCompleted ? await pending.Answer.Task : null;
    }

    /// <summary>Die Verbindung ist zu Ende. Beendet sie der Benutzer selbst, gilt seine Zustimmung nicht weiter.</summary>
    public void Ended(ActiveRemoteSessions.Entry entry)
    {
        foreach (var key in _allowed.Keys.Where(k => k.User == entry.User))
        {
            if (entry.EndedByUser) _allowed.TryRemove(key, out _);
            else if (active.All.All(e => e.User != entry.User)) _allowed[key] = _clock.GetUtcNow() + Grace;
        }
    }

    /// <summary>Meldet dem Server eine Antwort des Benutzers oder was der Techniker gerade macht, siehe <see cref="RemoteAnswers"/>.</summary>
    internal void Report(ActiveRemoteSessions.Entry entry, string answer, string account)
    {
        Reported?.Invoke(entry.Id, answer, account);
        if (ownComputer?.Server is not { State: HubConnectionState.Connected } server) return;
        _ = Task.Run(async () =>
        {
            try { await server.InvokeAsync(nameof(IAgentHubServer.ReportRemoteAnswer), entry.Id, answer, account); }
            catch (Exception ex) { logger.LogDebug("Antwort zur Fernwartung nicht gemeldet: {Message}", ex.Message); }
        });
    }

    // ---- Fenster des Benutzers ----

    /// <summary>Bildschirme, an denen gerade eine Frage oder eine Meldung stehen soll, und ob dort noch kein Fenster läuft.</summary>
    public IReadOnlyList<uint> MissingWindows()
    {
        var keys = _asking.Values.Select(p => p.Who.Key).ToHashSet();
        var shown = active.All.Where(e => e.Noticed).Select(e => e.Screen()).ToList();
        if (shown.Count > 0)
            foreach (var screen in shown.Distinct())
                if (Who(screen) is { } who) keys.Add(who.Key);
        var limit = _clock.GetUtcNow() - TimeSpan.FromSeconds(4);
        return keys.Where(k => !_windows.TryGetValue(k, out var seen) || seen < limit).ToList();
    }

    private List<ActiveRemoteSessions.Entry> NoticesFor(uint key)
    {
        var entries = active.All.Where(e => e.Noticed).ToList();
        if (entries.Count == 0) return entries;
        var console = entries.Any(e => e.Screen() is null) ? Who(null)?.Key : null;
        return entries.Where(e => (e.Screen() ?? console) == key).ToList();
    }

    public RemoteWindowState StateFor(InterfaceCaller caller)
    {
        var key = caller.Session ?? 0;
        _windows[key] = _clock.GetUtcNow();
        var pending = _asking.Values.Where(p => p.Who.Key == key).OrderBy(p => p.Until).FirstOrDefault();
        if (pending is { Seen: false })
        {
            // Die Zeit läuft erst, wenn die Frage zu sehen ist.
            pending.Until = _clock.GetUtcNow() + TimeSpan.FromSeconds(Math.Clamp(pending.Rules.Seconds, 5, 600));
            pending.Seen = true;
        }
        var visits = NoticesFor(key);
        var rules = pending?.Rules ?? visits.LastOrDefault()?.Rules;
        return new(pending is null ? null : new(pending.Entry.Id, pending.Entry.User, pending.Entry.ViewOnly, Math.Max(0, (int)(pending.Until - _clock.GetUtcNow()).TotalMilliseconds), Math.Clamp(pending.Rules.Seconds, 5, 600) * 1000, pending.Rules.ConnectAfter),
            visits.Select(e => new RemoteVisit(e.Id, e.User, e.Since, e.ViewOnly, e.Recording, e.InputLocked, e.Code)).ToList(), rules?.Company ?? "", rules?.Color ?? "",
            rules?.Logo is { Length: > 0 } logo ? Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(logo)))[..16] : "", visits.Any(e => e.Rules?.ShowDuration == true));
    }

    /// <summary>Das Fenster hat sich beendet; die nächste Frage braucht sofort ein neues.</summary>
    public void WindowClosed(InterfaceCaller caller) => _windows.TryRemove(caller.Session ?? 0, out _);

    public string? LogoFor(InterfaceCaller caller)
        => (_asking.Values.FirstOrDefault(p => p.Who.Key == caller.Session)?.Rules ?? NoticesFor(caller.Session ?? 0).LastOrDefault()?.Rules)?.Logo;

    /// <param name="answer">Nummer der Frage, dann „:yes“ oder „:no“.</param>
    public InterfaceResult Answer(string? answer, InterfaceCaller caller)
    {
        if (answer?.Split(':') is not [var id, "yes" or "no"] parts || !Guid.TryParse(id, out var ask) || !_asking.TryGetValue(ask, out var pending) || pending.Who.Key != caller.Session) return new(false, "none");
        pending.Answer.TrySetResult(parts[1] == "yes");
        return new(true);
    }

    /// <summary>Beenden geht aus der Meldung auch dann, wenn das Agent-Fenster ausgeschaltet ist.</summary>
    public ActiveRemoteSessions.Entry? NoticeOf(string? id, InterfaceCaller caller) => NoticesFor(caller.Session ?? 0).FirstOrDefault(e => e.Id.ToString() == id);
}
