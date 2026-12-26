using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Agents;

/// <summary>Stand des Wächters und seine letzten Eingriffe (ab 0.84.0), gespeichert als JSON am Gerät. Der neueste Eingriff steht vorne.</summary>
public sealed record AgentGuardState(GuardStatusDto Status, IReadOnlyList<GuardEventDto> Events)
{
    public const int MaxHours = 366 * 24;
    private const int MaxEvents = 10, MaxReport = 50;

    public static AgentGuardState? Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<AgentGuardState>(json) is { Status: not null, Events: not null } state ? state : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>So lange steht ein Eingriff direkt auf der Karte am Gerät (ab 0.89.0), danach nur noch unter „Frühere Eingriffe“.</summary>
    public const int ShownDays = 7;
    private const int Shown = 2;

    public (IReadOnlyList<GuardEventDto> Recent, IReadOnlyList<GuardEventDto> Earlier) Split(DateTimeOffset now)
    {
        var recent = Events.TakeWhile(e => now - e.AtUtc < TimeSpan.FromDays(ShownDays)).Take(Shown).ToList();
        return (recent, [.. Events.Skip(recent.Count)]);
    }

    public string ToJson() => JsonSerializer.Serialize(this);

    /// <summary>Pausen laufen auch ab, während das Gerät offline ist.</summary>
    public bool Paused(DateTimeOffset now) => Status.Paused && (Status.PausedUntilUtc is not { } until || until > now);

    /// <summary>Was die Meldung am Stand ändert und welche Eingriffe neu sind, die ältesten zuerst.</summary>
    public static (AgentGuardState? State, IReadOnlyList<GuardEventDto> Added) Next(AgentGuardState? before, GuardReportDto? report, DateTimeOffset now)
    {
        if (report?.Status is not { } s || !GuardKind.All.Contains(s.Kind)) return (null, []);
        var known = before?.Events ?? [];
        var added = (report.Events ?? []).Where(e => e is { Id.Length: > 0 and <= 40 } && GuardReason.All.Contains(e.Reason) && known.All(k => k.Id != e.Id))
            .DistinctBy(e => e.Id).Take(MaxReport)
            // Die Uhr eines Geräts kann vorgehen.
            .Select(e => e with { AtUtc = e.AtUtc > now ? now : e.AtUtc, DownSinceUtc = e.DownSinceUtc > e.AtUtc ? null : e.DownSinceUtc, Detail = Clip(e.Detail, 500) })
            .OrderBy(e => e.AtUtc).ToList();
        var status = s with { Problem = Clip(s.Problem, 300), PausedBy = Clip(s.PausedBy, 200), PausedUntilUtc = s.Paused ? s.PausedUntilUtc : null };
        return (new(status, [.. added.Concat(known).OrderByDescending(e => e.AtUtc).Take(MaxEvents)]), added);
    }

    private static string? Clip(string? text, int max) => string.IsNullOrWhiteSpace(text) ? null : AgentHub.Clip(text.Trim(), max);

    public static string Text(GuardEventDto e) => e.Reason switch
    {
        GuardReason.Stopped => "Der Agent war beendet und wurde wieder gestartet.",
        GuardReason.Crashed => "Der Agent ist abgestürzt oder wurde hart beendet und läuft wieder.",
        GuardReason.Hung => "Der Agent hat nicht mehr gearbeitet und wurde neu gestartet.",
        GuardReason.Boot => "Der Agent ist nach dem Einschalten nicht gestartet, das wurde nachgeholt.",
        _ => "Der Wächter lief nicht und wurde wieder gestartet.",
    };

    /// <summary>Beim Beenden ist die Einzelheit das Programm, von dem es ausging.</summary>
    public static string? Detail(GuardEventDto e) => e.Detail is not { } text ? null : e.Reason == GuardReason.Stopped ? $"Beendet über: {text}" : text;

    /// <summary>Nach einem Absturz ist oft nur bekannt, wann es auffiel. Dann stünde zweimal dieselbe Uhrzeit da.</summary>
    public static bool Took(GuardEventDto e) => e.AtUtc - e.DownSinceUtc >= TimeSpan.FromMinutes(1);

    /// <summary>Alles in einem Text, für den Activity Feed.</summary>
    public static string Sentence(GuardEventDto e)
        => string.Join(" · ", new[] { Text(e), Took(e) ? $"seit {e.DownSinceUtc!.Value.ToLocalTime():dd.MM. HH:mm}" : null, Detail(e) }.OfType<string>());

    /// <summary>Was dieser Wächter tut.</summary>
    public string Explain() => Status.Kind == GuardKind.System
        ? "Home Assistant startet die App nach einem Absturz neu. Arbeitet der Agent nicht mehr, startet er sich selbst neu."
        : "Läuft der Agent nicht oder arbeitet er nicht mehr, wird er neu gestartet, meist nach höchstens fünf Minuten. Das gilt auch, wenn ihn jemand auf dem Gerät beendet hat.";
}
