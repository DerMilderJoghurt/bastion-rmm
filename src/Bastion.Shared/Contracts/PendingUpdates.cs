namespace Bastion.Shared.Contracts;

/// <summary>
/// Ausstehende Updates aus dem Ergebnis eines Suchlaufs (ab 0.44.0). Agent (Inventar) und Server (Live-Abfrage der Geräteseite)
/// nutzen dieselben Regeln, damit Cockpit, Übersicht und Geräteseite dieselben Zahlen zeigen.
/// </summary>
public static class PendingUpdates
{
    /// <summary>Höchstens so viele Software-Updates gehen ins Inventar.</summary>
    public const int MaxSoftware = 500;
    /// <summary>Höchstens so viele Windows-Updates gehen ins Inventar.</summary>
    public const int MaxSystem = 200;
    /// <summary>Kennung, die Microsoft der Klasse „Treiber“ gibt.</summary>
    public const string DriverId = "ebfc1fc5-71a4-4f7b-9aca-3b9a503104a0";

    /// <summary>Programme aus winget, Homebrew, Erweiterungen, Snap, Flatpak und Microsoft AutoUpdate sowie Office mit neuerer Version, ohne Paketverwaltung des Systems.</summary>
    public static List<AppVersionDto> Software(IEnumerable<AppVersionDto> apps)
        => apps.Where(a => (a.Source is "winget" or "brew" or "cask" or "mau" or "snap" or "flatpak" or "office" || Extensions.ExtensionPackage.IsId(a.Source)) && !string.IsNullOrEmpty(a.Available) && a.Available != a.Version)
            .Select(a => a with { Description = null, Installed = null })
            .Take(MaxSoftware).ToList();

    /// <summary>Windows-Updates: Anwendungs-Updates stehen mit in der Liste, sie tragen als Einzige eine Quelle.</summary>
    public static List<UpdateDto> Windows(IEnumerable<UpdateDto> updates) => updates.Where(u => string.IsNullOrEmpty(u.Source)).ToList();

    /// <summary>
    /// Übernimmt das Suchergebnis der Live-Abfrage in den gespeicherten Zustand. Null, wenn es nichts Neues gibt
    /// (noch nicht gesucht, Auftrag läuft noch oder gleicher Stand).
    /// </summary>
    public static AgentHealthDto? Merge(AgentHealthDto? stored, UpdateStateDto state, bool windows)
    {
        if (state.Job is not null || (state.ScannedUtc is null && state.Apps is not { Count: > 0 })) return null;
        var old = stored ?? new AgentHealthDto(null, null, null, null);
        var software = Software(state.Apps ?? []);
        var system = windows ? Windows(state.Available) : state.Available;
        var result = old with
        {
            AppUpdateList = software,
            AppUpdates = windows ? software.Count : old.AppUpdates,
            OsUpdates = state.ScannedUtc is null ? old.OsUpdates : system.Count,
            OsUpdateList = windows && state.ScannedUtc is not null ? system.Take(MaxSystem).ToList() : old.OsUpdateList,
            OptionalUpdates = windows && state.ScannedUtc is not null ? state.Optional?.Take(MaxSystem).ToList() : old.OptionalUpdates,
        };
        return result.AppUpdates == old.AppUpdates && result.OsUpdates == old.OsUpdates
            && Same(result.AppUpdateList, old.AppUpdateList) && Same(result.OsUpdateList, old.OsUpdateList) && Same(result.OptionalUpdates, old.OptionalUpdates) ? null : result;
    }

    /// <summary>
    /// Nach einem Neustart hat der Agent noch nicht gesucht und meldet null. Dann gilt der letzte bekannte Stand weiter,
    /// statt dass die Updates bis zum Ende des Suchlaufs verschwinden.
    /// </summary>
    public static AgentHealthDto KeepLast(AgentHealthDto reported, AgentHealthDto? stored)
        => stored is null ? reported : reported with
        {
            AppUpdateList = reported.AppUpdateList ?? stored.AppUpdateList,
            AppUpdates = reported.AppUpdates ?? stored.AppUpdates,
            OsUpdates = reported.OsUpdates ?? stored.OsUpdates,
            OsUpdateList = reported.OsUpdateList ?? stored.OsUpdateList,
            // Hat der Agent gesucht, gilt sein Stand, auch wenn es keine optionalen mehr gibt.
            OptionalUpdates = reported.OptionalUpdates ?? (reported.OsUpdateList is null ? stored.OptionalUpdates : null),
        };

    private static bool Same<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b) => a is null || b is null ? a is null && b is null : a.SequenceEqual(b);
}
