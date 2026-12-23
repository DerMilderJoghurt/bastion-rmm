namespace Bastion.Shared.Contracts;

/// <summary>Ein fehlgeschlagenes Update, das seither nicht geklappt hat (ab 0.68.3).</summary>
/// <param name="Id">Kennung wie in der Liste der verfügbaren Updates, damit sich das Update erneut starten lässt.</param>
/// <param name="Version">Version, die eingespielt werden sollte.</param>
/// <param name="Open">Steht noch zur Installation bereit. Trägt erst der Server ein.</param>
public sealed record FailedUpdateDto(string Id, string Title, string? Source, string? Version, DateTimeOffset? Date, string? Reason, string? Kb = null, bool Open = false);

/// <summary>
/// Fehlgeschlagene Updates aus zwei Quellen: dem Verlauf des Systems (Windows Update, apt) und dem, was der Agent beim Einspielen
/// selbst gemerkt hat (ab Agent 0.67.1), denn winget, Chocolatey und Homebrew führen kein Protokoll. Hat es später geklappt, zählt der Fehler nicht mehr.
/// </summary>
public static class FailedUpdates
{
    /// <summary>apt oder dnf für alle Pakete zusammen, ein einzelnes lässt sich dann nicht nennen.</summary>
    public const string AllPackages = "packages:all";
    public static readonly TimeSpan Retention = TimeSpan.FromDays(90);
    public const int Max = 100;

    public static UpdateStateDto Apply(UpdateStateDto state, DateTimeOffset now) => state with { Failures = List(state, now) };

    public static List<FailedUpdateDto> List(UpdateStateDto state, DateTimeOffset now)
    {
        var history = state.History ?? [];
        var fromHistory = history.Where(h => h.Status == "failed" && !history.Any(later => later.Status == "installed" && later.Date > h.Date && Same(later, h)))
            .Select(h => new FailedUpdateDto(h.Id, h.Title, state.Source, null, h.Date, Explain(h.Reason), h.Kb));
        var open = (state.Available ?? []).Select(u => u.Id).Concat((state.Extras ?? []).Where(x => x.Action is not null).Select(x => x.Id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if ((state.Available ?? []).Any(u => string.IsNullOrEmpty(u.Source))) open.Add(AllPackages);
        // Mehrere Versuche mit demselben Update sind eine Zeile, es zählt der letzte.
        return (state.Failures ?? []).Concat(fromHistory).Where(f => f.Date is null || f.Date > now - Retention)
            .GroupBy(f => f.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.OrderByDescending(f => f.Date).ThenBy(f => f.Reason is null).First())
            .OrderByDescending(f => f.Date).Take(Max).Select(f => f with { Open = open.Contains(f.Id) }).ToList();
    }

    /// <summary>Neue Virensignaturen und Monatswerkzeuge haben jedes Mal eine andere Kennung, aber dieselbe KB-Nummer.</summary>
    private static bool Same(UpdateDto a, UpdateDto b)
        => a.Id.Equals(b.Id, StringComparison.OrdinalIgnoreCase) || a.Kb is { Length: > 0 } kb && kb.Equals(b.Kb, StringComparison.OrdinalIgnoreCase);

    /// <summary>Häufige Fehlernummern von Windows Update in Worten; andere Texte bleiben, wie sie sind.</summary>
    public static string? Explain(string? reason) => reason?.ToUpperInvariant() switch
    {
        null or "" => null,
        "0X80070005" => "Zugriff verweigert (0x80070005).",
        "0X80070020" => "Eine Datei war in Benutzung (0x80070020).",
        "0X80070070" => "Zu wenig Speicherplatz (0x80070070).",
        "0X80070643" => "Das Installationsprogramm des Updates meldet einen Fehler (0x80070643).",
        "0X800F081F" => "Windows fehlen Dateien für dieses Update (0x800F081F).",
        "0X80240017" => "Das Update passt nicht zu diesem Gerät (0x80240017).",
        "0X80240034" => "Der Download ist fehlgeschlagen (0x80240034).",
        "0X8024402C" or "0X80072EE7" or "0X80072EE2" => $"Der Update-Server war nicht erreichbar ({reason}).",
        var code when code.StartsWith("0X", StringComparison.Ordinal) => $"Windows Update meldet {reason}.",
        _ => reason,
    };
}
