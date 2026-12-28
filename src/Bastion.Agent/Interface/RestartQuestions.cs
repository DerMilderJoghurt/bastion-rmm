using System.Collections.Concurrent;
using System.Security.Cryptography;
using Bastion.Agent.Channels;
using Bastion.Agent.Updates;

namespace Bastion.Agent.Interface;

/// <summary>Frage nach dem Neustart, die ein Benutzer gerade beantworten soll.</summary>
/// <param name="More">So oft fragt der Agent danach noch.</param>
/// <param name="Every">Minuten bis zur nächsten Frage.</param>
/// <param name="Asks">So oft darf der Benutzer insgesamt verschieben.</param>
/// <param name="End">Dann startet das Gerät spätestens von selbst neu.</param>
/// <param name="Next">Bis dahin reicht das Verschieben. Es zählt ab dem Erscheinen der Frage, wer spät antwortet, gewinnt also weniger als <paramref name="Every"/>.</param>
/// <param name="Due">Verschieben geht nicht mehr, nach Ablauf der Zeit startet das Gerät von selbst neu.</param>
public sealed record RestartQuestion(int More, int Every, bool Due, string Company = "", string Color = "", string? Logo = null, int Asks = 0, DateTimeOffset End = default, DateTimeOffset Next = default)
{
    /// <summary>Für die Meldung von Windows, wenn das eigene Fenster nicht aufgeht. Sie hat nur „Ja“ und „Nein“.</summary>
    internal string Plain(int minutes)
        => Due ? $"Updates sind installiert. Das Gerät startet {When(End)} von selbst neu, also in {(minutes == 1 ? "1 Minute" : $"{minutes} Minuten")}. Bitte speichern Sie Ihre Arbeit.\n\nJetzt sofort neu starten?"
            : $"Updates sind installiert und brauchen einen Neustart. Bitte speichern Sie vorher Ihre Arbeit.\n\nJetzt neu starten?\n\nBei „Nein“ "
                + $"wird der Neustart {(Next == default ? $"um {Span(Every)}" : $"bis {Next.ToLocalTime():HH:mm} Uhr")} verschoben. Bisher {Math.Max(Asks, More + 1) - More - 1} von {Math.Max(Asks, More + 1)} Mal verschoben. Spätestens {When(End)} startet der Computer von selbst neu.";

    /// <summary>„um 21:30 Uhr“, an einem anderen Tag „am 28.12. um 01:30 Uhr“.</summary>
    private static string When(DateTimeOffset time) => time.ToLocalTime() is var at && at.Date == DateTime.Today ? $"um {at:HH:mm} Uhr" : $"am {at:dd.MM.} um {at:HH:mm} Uhr";

    internal static string Span(int minutes) => minutes == 1 ? "eine Minute" : minutes % 60 != 0 ? $"{minutes} Minuten" : minutes == 60 ? "eine Stunde" : $"{minutes / 60} Stunden";
}

/// <summary>Antwort an das Fenster (<c>bastion-connect restart</c>), siehe src/Bastion.Connect/restart.go.</summary>
/// <param name="Left">Restzeit in Millisekunden.</param>
/// <param name="End">Spätester Neustart, Millisekunden seit 1970.</param>
/// <param name="Next">Bis dahin reicht das Verschieben (ab 0.95.1), 0 = geht nicht mehr.</param>
public sealed record RestartView(bool Quit, string Id = "", int More = 0, int Every = 0, bool Due = false, int Left = 0, int Total = 0, string Company = "", string Color = "", string LogoId = "", int Asks = 0, long End = 0, long Next = 0);

/// <summary>Fragt im Fenster von Bastion Connect nach dem Neustart (ab 0.94.3). Fehlt das Programm oder meldet sich das Fenster nicht, fragt Windows selbst.</summary>
public sealed class RestartQuestions(ILogger<RestartQuestions> logger, TimeProvider? clock = null)
{
    internal static readonly Version ProgramVersion = new(1, 18, 0);
    private const string Title = "Neustart nach Updates";
    private const int MaxTries = 3;

    private sealed class Pending(RestartQuestion question, string account, DateTimeOffset until, TimeSpan total)
    {
        public readonly string Id = Guid.NewGuid().ToString("N");
        public RestartQuestion Question => question;
        public string Account => account;
        public DateTimeOffset Until => until;
        public TimeSpan Total => total;
        /// <summary>Wann das Fenster zuletzt nachgesehen hat, 0 = noch nie.</summary>
        public long Seen;
        public readonly TaskCompletionSource<bool?> Answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<uint, Pending> _asking = new();

    /// <summary>So lange darf das Programm noch herunterladen, und so lange darf ein Fenster brauchen, bis es sich meldet.</summary>
    internal TimeSpan Download { get; init; } = TimeSpan.FromSeconds(30);
    internal TimeSpan Wait { get; init; } = TimeSpan.FromSeconds(7);
    /// <summary>Programmdatei von Bastion Connect, null = fehlt oder ist zu alt.</summary>
    internal Func<string?> Tool { get; init; } = () => OwnComputer.IsAtLeast(AgentToolPaths.CurrentVersion("connect"), ProgramVersion) ? AgentToolPaths.Find("connect", OwnComputer.ProgramFile) : null;
    internal Func<uint, string, Task> Open { get; init; } = (session, tool) => ChatWindowService.RunAsync(session, tool, "restart");
    /// <summary>Frage von Windows, null = keine Antwort.</summary>
    internal Func<uint, string, TimeSpan, bool?> Plain { get; init; } = (session, text, limit) => OperatingSystem.IsWindows() ? PlainQuestion.Windows(session, Title, text, limit) : null;

    /// <summary>true = jetzt neu starten, false = verschieben oder „OK“, null = keine Antwort.</summary>
    public async Task<bool?> AskAsync(NoticeScreen screen, RestartQuestion question, TimeSpan limit)
    {
        // Die nächste Vorwarnung ersetzt die vorige, auch wenn deren Fenster noch offen ist.
        if (_asking.TryRemove(screen.Key, out var before)) before.Answer.TrySetResult(null);
        var pending = _asking[screen.Key] = new Pending(question, screen.Account, _clock.GetUtcNow() + limit, limit);
        try
        {
            logger.LogInformation("Neustart nach Updates: {Account} wird gefragt{Kind}", screen.Account, question.Due ? ", ob es gleich losgehen soll" : "");
            var answer = await WindowAsync(screen, pending);
            logger.LogInformation("Neustart nach Updates: {Account} {Answer}", screen.Account, answer switch { true => "startet jetzt neu", false => question.Due ? "wartet ab" : "verschiebt", _ => "hat nicht geantwortet" });
            return answer;
        }
        finally { _asking.TryRemove(new(screen.Key, pending)); }
    }

    private async Task<bool?> WindowAsync(NoticeScreen screen, Pending pending)
    {
        var (tries, started, last) = (0, _clock.GetTimestamp(), 0L);
        while (_clock.GetUtcNow() < pending.Until)
        {
            var seen = Volatile.Read(ref pending.Seen);
            // Ein Fenster, das sich gemeldet hat und dann verschwindet, geht noch einmal auf.
            if (seen == 0 || _clock.GetElapsedTime(seen) > Wait)
            {
                if (Tool() is not { } tool)
                {
                    if (_clock.GetElapsedTime(started) >= Download) return await PlainAsync(screen, pending, "Bastion Connect fehlt oder ist zu alt");
                }
                else if (last == 0 || _clock.GetElapsedTime(last) >= Wait)
                {
                    if (seen == 0 && tries >= MaxTries) return await PlainAsync(screen, pending, "das eigene Fenster ging nicht auf");
                    (tries, last) = (tries + 1, _clock.GetTimestamp());
                    try { await Open(screen.Key, tool); }
                    catch (Exception ex) { logger.LogInformation("Fenster für den Neustart nicht gestartet: {Message}", ex.Message); }
                }
            }
            if (await Task.WhenAny(pending.Answer.Task, Task.Delay(TimeSpan.FromMilliseconds(500))) == pending.Answer.Task) return await pending.Answer.Task;
        }
        return null;
    }

    private async Task<bool?> PlainAsync(NoticeScreen screen, Pending pending, string reason)
    {
        logger.LogInformation("Neustart nach Updates: Windows fragt {Account}, {Reason}", screen.Account, reason);
        var left = pending.Until - _clock.GetUtcNow();
        // Geht das Fenster doch noch auf, zählt die Antwort von dort nicht mehr.
        _asking.TryRemove(new(screen.Key, pending));
        return left <= TimeSpan.Zero ? null : await Task.Run(() => Plain(screen.Key, pending.Question.Plain((int)Math.Ceiling(left.TotalMinutes)), left));
    }

    // ---- Für das Fenster ----

    private Pending? For(InterfaceCaller caller) => caller.Session is { } session && _asking.TryGetValue(session, out var pending) && _clock.GetUtcNow() < pending.Until && !pending.Answer.Task.IsCompleted ? pending : null;

    public RestartView Current(InterfaceCaller caller)
    {
        if (For(caller) is not { } pending) return new(true);
        Volatile.Write(ref pending.Seen, _clock.GetTimestamp());
        var q = pending.Question;
        return new(false, pending.Id, q.More, q.Every, q.Due, Math.Max(0, (int)(pending.Until - _clock.GetUtcNow()).TotalMilliseconds), (int)pending.Total.TotalMilliseconds, q.Company, q.Color,
            q.Logo is { Length: > 0 } logo ? Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(logo)))[..16] : "", q.Asks, q.End == default ? 0 : q.End.ToUnixTimeMilliseconds(), q.Next == default ? 0 : q.Next.ToUnixTimeMilliseconds());
    }

    public string? Logo(InterfaceCaller caller) => For(caller)?.Question.Logo;

    /// <param name="answer">Nummer der Frage, dann „:yes“ oder „:no“.</param>
    public InterfaceResult Answer(InterfaceCaller caller, string? answer)
    {
        if (answer?.Split(':') is not [var id, "yes" or "no"] parts || For(caller) is not { } pending || pending.Id != id) return new(false, "none");
        pending.Answer.TrySetResult(parts[1] == "yes");
        return new(true);
    }
}
