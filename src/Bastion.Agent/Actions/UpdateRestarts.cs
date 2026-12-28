using System.Diagnostics;
using System.Text.Json;
using Bastion.Agent.Interface;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Neustart nach Updates mit Rückfrage beim Benutzer (ab 0.94.0). Darf er verschieben, fragt der Agent mehrmals und startet danach mit Vorwarnung neu, sonst gibt es
/// gleich die Vorwarnung. Das macht der Agent allein, damit es auch ohne Verbindung zum Server weitergeht. Ist niemand angemeldet, startet das Gerät sofort neu.
/// </summary>
public sealed class UpdateRestarts(UpdateManager updates, RestartQuestions questions, TimeProvider time, ILogger<UpdateRestarts> logger) : BackgroundService
{
    /// <param name="Left">So oft wird noch gefragt.</param>
    /// <param name="Every">Minuten bis zur nächsten Frage, gezählt ab dem Erscheinen der vorigen. So steht die Uhrzeit des Neustarts von Anfang an fest.</param>
    /// <param name="BootUtc">Startet das Gerät vorher aus einem anderen Grund neu, ist alles erledigt.</param>
    /// <param name="Due">Verschieben geht nicht mehr, bei <paramref name="NextUtc"/> startet das Gerät neu.</param>
    /// <param name="Warned">Letzte Vorwarnung, in Minuten vor dem Neustart.</param>
    /// <param name="Asks">So oft darf der Benutzer insgesamt verschieben.</param>
    /// <param name="Done">Der Neustart ist ausgelöst. Bleibt gespeichert, weil das Gerät meist schon aus ist, bevor das Ergebnis beim Server ankommt.</param>
    internal sealed record State(string Job, bool Postpone, int Left, int Every, DateTimeOffset NextUtc, DateTimeOffset BootUtc, bool Due = false, int Warned = 0, string Company = "", string Color = "", string? Logo = null, IReadOnlyList<int>? Warnings = null, int Asks = 0, bool Done = false)
    {
        internal IReadOnlyList<int> Steps => Warnings is { Count: > 0 } own ? own : UpdateRestarts.Warnings;

        /// <summary>Dann startet das Gerät spätestens neu, wenn der Benutzer ab <paramref name="from"/> alle übrigen Male verschiebt oder nicht antwortet.</summary>
        internal DateTimeOffset End(DateTimeOffset from) => Due ? NextUtc : from.AddMinutes(Left * Every + Steps[0]);
    }

    /// <summary>Ab Werk, sonst bestimmt es die Richtlinie: So viele Minuten vor dem Neustart kommt die Vorwarnung, auch wenn der Benutzer die vorige mit „OK“ geschlossen hat.</summary>
    internal static readonly IReadOnlyList<int> Warnings = [30, 15, 5, 1];
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(60), AtOnce = TimeSpan.FromSeconds(5), Late = TimeSpan.FromMinutes(1);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly Lock _gate = new();
    private State? _state;

    internal string FilePath { get; init; } = Path.Combine(AgentPaths.DefaultDataDirectory(), "update-restart.json");
    /// <summary>Sitzungen, in denen jemand angemeldet ist.</summary>
    internal Func<IReadOnlyList<NoticeScreen>> Screens { get; init; } = SessionPeople.Screens;
    internal Func<NoticeScreen, RestartQuestion, TimeSpan, Task<bool?>> Ask { get; init; } = questions.AskAsync;
    /// <summary>Neustart in so vielen Sekunden, mit Text für den Benutzer.</summary>
    internal Func<int, string, Task> Restart { get; init; } = RestartAsync;
    internal Func<DateTimeOffset> Boot { get; init; } = () => DateTimeOffset.UtcNow.AddMilliseconds(-Environment.TickCount64);

    private static async Task RestartAsync(int seconds, string text)
    {
        var tool = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
        // Ein schon geplanter Neustart ließe den neuen sonst scheitern.
        using (var stop = Process.Start(new ProcessStartInfo(tool, ["/a"]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true })!) await stop.WaitForExitAsync();
        using var p = Process.Start(new ProcessStartInfo(tool, ["/r", "/f", "/t", seconds.ToString(), "/d", "p:2:17", "/c", text]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true })!;
        await p.WaitForExitAsync();
        if (p.ExitCode != 0) throw new InvalidOperationException($"shutdown.exe meldet Fehler {p.ExitCode}.");
    }

    public AgentActionResult Start(IReadOnlyDictionary<string, string> args)
    {
        var job = InstallJobs.NewId();
        int Number(string key, int normal, int max) => int.TryParse(args.GetValueOrDefault(key), out var n) ? Math.Clamp(n, 1, max) : normal;
        var (postpone, asks, every) = (args.GetValueOrDefault("postpone") == "1", Number("asks", 3, 20), Number("every", 60, 24 * 60));
        State state;
        string? old;
        lock (_gate)
        {
            old = _state?.Job;
            Save(state = new(job, postpone, postpone ? asks : 0, every, time.GetUtcNow(), Boot(), false, 0, args.GetValueOrDefault("company") ?? "", args.GetValueOrDefault("color") ?? "", args.GetValueOrDefault("logo"), Steps(args.GetValueOrDefault("warnings")), postpone ? asks : 0));
        }
        var reason = args.GetValueOrDefault("why") is { Length: > 0 } why ? $" ({why})" : "";
        if (postpone) logger.LogInformation("Neustart nach Updates steht an{Why}. Der Benutzer darf ihn bis zu {Asks} Mal um {Every} verschieben, {Steps} vorher, spätester Neustart {End}", reason, asks, Span(every), Announced(state.Steps), At(state.End(state.NextUtc)));
        else logger.LogInformation("Neustart nach Updates steht an{Why}. Der Benutzer darf ihn nicht verschieben, {Steps} vorher", reason, Announced(state.Steps));
        if (old is not null) updates.Complete(old, true, "Eine neue Rückfrage hat diese ersetzt.");
        try { _wake.Release(); } catch (SemaphoreFullException) { }
        return new(true, "Der Benutzer wird gefragt.", AgentActions.JobPrefix + job);
    }

    internal static IReadOnlyList<int> Steps(string? list)
        => [.. (list ?? "").Split(',').Select(t => int.TryParse(t, out var n) ? n : 0).Where(n => n is > 0 and <= 240).Distinct().OrderDescending().Take(10)];

    private void Save(State? state)
    {
        _state = state;
        try { if (state is null) File.Delete(FilePath); else File.WriteAllText(FilePath, JsonSerializer.Serialize(state)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("Rückfrage zum Neustart nicht gespeichert: {Message}", ex.Message); }
    }

    /// <summary>Nach einem Neustart des Dienstes geht es weiter, nach einem Neustart des Geräts ist nichts mehr zu tun.</summary>
    internal void Restore()
    {
        try
        {
            if (!File.Exists(FilePath) || JsonSerializer.Deserialize<State>(File.ReadAllText(FilePath)) is not { } saved) return;
            lock (_gate)
            {
                if ((Boot() - saved.BootUtc).Duration() < TimeSpan.FromMinutes(5))
                {
                    // Der Neustart wurde abgebrochen, das Ergebnis ist schon gemeldet.
                    if (saved.Done) { Save(null); return; }
                    _state = saved;
                    // Das Fenster ist mit dem Dienst zugegangen, deshalb kommt die letzte Vorwarnung noch einmal.
                    if (saved.Due) _state = saved with { Warned = int.MaxValue };
                    return;
                }
                Save(null);
            }
            logger.LogInformation("Neustart nach Updates erledigt, das Gerät wurde neu gestartet");
            updates.Complete(saved.Job, true, "Das Gerät wurde neu gestartet.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { logger.LogWarning("Rückfrage zum Neustart nicht gelesen: {Message}", ex.Message); }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return;
        Restore();
        try
        {
            while (true)
            {
                try { await TickAsync(); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Neustart nach Updates fehlgeschlagen");
                    Finish(false, ex.Message);
                }
                await _wake.WaitAsync(Pause(), ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Bis zum nächsten Blick, bei einer Vorwarnung auf die Sekunde genau.</summary>
    internal TimeSpan Pause()
    {
        State? state;
        lock (_gate) state = _state;
        var most = TimeSpan.FromSeconds(15);
        if (state is null) return most;
        var left = state.NextUtc - time.GetUtcNow();
        if (!state.Due) return left <= TimeSpan.Zero ? TimeSpan.FromSeconds(1) : left < most ? left + TimeSpan.FromMilliseconds(50) : most;
        var next = state.Steps.Where(m => m < state.Warned).Select(m => left - TimeSpan.FromMinutes(m)).Append(left).Where(t => t > TimeSpan.Zero).DefaultIfEmpty(TimeSpan.Zero).Min();
        return next < most ? next + TimeSpan.FromMilliseconds(50) : most;
    }

    /// <param name="ok">Der Neustart ist ausgelöst. Das Ergebnis geht sofort hinaus und nach dem Start noch einmal, falls es nicht mehr ankam.</param>
    private void Finish(bool ok, string text)
    {
        State? state;
        lock (_gate)
        {
            state = _state;
            Save(ok && state is not null ? state with { Done = true } : null);
            _state = null;
        }
        if (state is null) return;
        if (ok) logger.LogInformation("Neustart nach Updates: {Text}", text);
        updates.Complete(state.Job, ok, text);
    }

    private static string Span(int minutes) => RestartQuestion.Span(minutes);
    /// <summary>„Vorwarnungen 30, 15, 5, 1 Minuten“, bei einer einzigen „Vorwarnung 1 Minute“.</summary>
    internal static string Announced(IReadOnlyList<int> steps) => $"Vorwarnung{(steps.Count == 1 ? "" : "en")} {string.Join(", ", steps)} Minute{(steps is [1] ? "" : "n")}";
    private static string At(DateTimeOffset when) => when.ToLocalTime().ToString("dd.MM. HH:mm:ss");

    /// <summary>War das Gerät zum Termin im Ruhezustand, zählt alles ab jetzt neu. Sonst gilt der Termin, auf den sich die angezeigte Uhrzeit bezieht.</summary>
    private DateTimeOffset From(DateTimeOffset planned)
    {
        var now = time.GetUtcNow();
        return now - planned > Late ? now : planned;
    }

    internal async Task TickAsync()
    {
        State? state;
        lock (_gate) state = _state;
        if (state is { Due: true }) { await CountDownAsync(state); return; }
        if (state is null || state.NextUtc > time.GetUtcNow()) return;
        var screens = Screens();
        if (screens.Count == 0)
        {
            await Restart((int)Soon.TotalSeconds, "Updates sind installiert, das Gerät startet neu.");
            Finish(true, "Niemand war angemeldet, das Gerät startet neu.");
            return;
        }
        if (state.Left <= 0)
        {
            lock (_gate)
            {
                if (_state?.Job != state.Job) return;
                Save(state = state with { Due = true, Warned = int.MaxValue, NextUtc = From(state.NextUtc).AddMinutes(state.Steps[0]) });
            }
            await CountDownAsync(state);
            return;
        }
        var (left, from) = (state.Left - 1, From(state.NextUtc));
        logger.LogInformation("Neustart nach Updates: Frage an {Count}, {Done} von {Asks} Mal verschoben, spätester Neustart {End}", People(screens.Count), Math.Max(state.Asks - state.Left, 0), Math.Max(state.Asks, state.Left), At(state.End(from)));
        // Höchstens bis zur Hälfte offen, damit nach einer späten Antwort nicht gleich die nächste Frage kommt.
        var yes = await AskAllAsync(screens, new(left, state.Every, false, state.Company, state.Color, state.Logo, Math.Max(state.Asks, state.Left), state.End(from), from.AddMinutes(state.Every)), from.AddMinutes(Math.Min(state.Every / 2.0, 30)) - time.GetUtcNow());
        lock (_gate)
        {
            // Während der Frage kann eine neue dazugekommen sein.
            if (_state?.Job != state.Job) return;
            if (!yes)
            {
                Save(state with { Left = left, NextUtc = from.AddMinutes(state.Every) });
                logger.LogInformation("Neustart nach Updates um {Every} auf {Next} verschoben, {Then}, spätester Neustart {End}", Span(state.Every), At(from.AddMinutes(state.Every)), left == 0 ? "danach startet das Gerät mit einer Vorwarnung neu" : left == 1 ? "danach fragt der Agent ein letztes Mal" : $"danach fragt der Agent noch {left} Mal", At(state.End(from)));
                return;
            }
        }
        await Restart((int)AtOnce.TotalSeconds, "Updates sind installiert, das Gerät startet neu.");
        Finish(true, "Der Benutzer hat dem Neustart zugestimmt.");
    }

    /// <summary>Warnt so oft vorher, wie es die Richtlinie sagt, und startet dann neu. Die Zeit läuft hier und nicht in Windows, sonst käme zusätzlich dessen eigene Meldung.</summary>
    private async Task CountDownAsync(State state)
    {
        var left = state.NextUtc - time.GetUtcNow();
        if (left < -Late)
        {
            // Wer das Gerät gerade erst wieder aufklappt, soll nicht sofort seine Arbeit verlieren.
            lock (_gate)
            {
                if (_state?.Job != state.Job) return;
                Save(state = state with { Warned = int.MaxValue, NextUtc = time.GetUtcNow().AddMinutes(state.Steps[0]) });
            }
            left = state.NextUtc - time.GetUtcNow();
            logger.LogInformation("Neustart nach Updates: Das Gerät war zum Termin im Ruhezustand, die Vorwarnungen beginnen von vorn. Neustart um {At}", At(state.NextUtc));
        }
        if (left <= TimeSpan.Zero)
        {
            await Restart((int)AtOnce.TotalSeconds, "Updates sind installiert, das Gerät startet neu.");
            Finish(true, "Das Gerät startet nach der Vorwarnung neu.");
            return;
        }
        // War der Dienst zwischendurch aus, kommt nur die Vorwarnung, die jetzt passt.
        var warning = state.Steps.Where(m => left <= TimeSpan.FromMinutes(m)).DefaultIfEmpty(state.Steps[0]).Min();
        if (warning >= state.Warned) return;
        lock (_gate)
        {
            if (_state?.Job != state.Job) return;
            Save(state = state with { Warned = warning });
        }
        var screens = Screens();
        logger.LogInformation("Neustart nach Updates: Vorwarnung {Minutes} vorher an {Count}, das Gerät startet um {At} neu", warning == 1 ? "1 Minute" : $"{warning} Minuten", People(screens.Count), state.NextUtc.ToLocalTime().ToString("HH:mm:ss"));
        ShowWarning(state, screens);
    }

    private static string People(int count) => count == 1 ? "1 Benutzer" : $"{count} Benutzer";

    /// <summary>Alle sehen sie. Wer nicht warten will, startet gleich neu, bei mehreren Benutzern nur mit Zustimmung von allen. Darauf wartet hier niemand.</summary>
    private void ShowWarning(State state, IReadOnlyList<NoticeScreen> screens)
        => _ = Task.Run(async () =>
        {
            try
            {
                var answers = await Task.WhenAll(screens.Where(s => s.State != "disconnected").Select(s => Ask(s, new(0, state.Every, true, state.Company, state.Color, state.Logo, state.Asks, state.NextUtc), state.NextUtc - time.GetUtcNow())));
                if (answers.Length == 0 || answers.Length < screens.Count || answers.Any(a => a != true)) return;
                lock (_gate)
                {
                    if (_state is not { Due: true } due || due.Job != state.Job) return;
                    Save(due with { NextUtc = time.GetUtcNow() });
                }
                logger.LogInformation("Neustart nach Updates: Der Benutzer wollte nicht warten, das Gerät startet jetzt neu");
                try { _wake.Release(); } catch (SemaphoreFullException) { }
            }
            catch (Exception ex) { logger.LogWarning(ex, "Vorwarnung zum Neustart nicht angezeigt"); }
        });

    /// <summary>Auf einem Gerät mit mehreren Benutzern entscheidet niemand für die anderen: Alle müssen zustimmen, auch getrennte Sitzungen zählen.</summary>
    private async Task<bool> AskAllAsync(IReadOnlyList<NoticeScreen> screens, RestartQuestion question, TimeSpan limit)
    {
        if (screens.Any(s => s.State == "disconnected")) return false;
        var answers = await Task.WhenAll(screens.Select(s => Ask(s, question, limit)));
        return answers.All(a => a == true);
    }
}
