using Bastion.Server.Updates;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Agents;

/// <summary>Welche gemeldeten Fehler des Agents gerade noch bestehen und wie ernst sie sind (ab 0.49.0).</summary>
public static class AgentProblems
{
    /// <summary>Ab dieser Version zählt der Agent eine Stunde lang und streicht Erledigtes selbst; ältere sammeln 24 Stunden.</summary>
    public const string HourlyVersion = "0.48.0";
    /// <summary>Der Agent in Go sammelte noch bis vor dieser Version 24 Stunden (ab 0.84.1).</summary>
    public const string GoHourlyVersion = "0.88.1";

    /// <summary>Gelten die gemeldeten Zahlen für eine Stunde?</summary>
    public static bool IsHourly(string? version, string? rid)
        => AgentFeatures.Supports(version, IsGo(version, rid) ? GoHourlyVersion : HourlyVersion);

    private static bool IsGo(string? version, string? rid)
        => rid?.StartsWith("go-", StringComparison.OrdinalIgnoreCase) == true || AgentSwitch.Concerns(rid) && !AgentSwitch.IsOld(version, rid);

    public static IReadOnlyList<AgentProblemDto> Current(AgentHealthDto? health, DateTimeOffset now)
        => health?.Problems?.Where(p => now - p.LastUtc <= AgentProblemDto.CurrentFor
            // Den Bericht schickt der Agent über die Verbindung: Kommt er an, sind Verbindungsfehler darin schon behoben.
            && p.Source is not ("AgentConnectionService" or "Verbindung")).ToList() ?? [];

    /// <summary>Teile des Inventars, die der Server nicht speichern konnte (ab 0.52.1), stehen vor den Meldungen des Agents.</summary>
    internal static IEnumerable<AgentProblemDto> WithFailed(IReadOnlyList<AgentProblemDto>? reported, IReadOnlyCollection<string> failed, DateTimeOffset now)
        => failed.Count == 0 ? reported ?? []
            : [new AgentProblemDto("WARN", "InventoryCollector", $"Vom Server nicht gespeichert: {string.Join(", ", failed)}. Der Grund steht im Server-Log.", 1, now), .. reported ?? []];

    /// <summary>Wesentliches fällt aus: Der Agent ist gestört. Sonst ist er nur beeinträchtigt.</summary>
    public static bool IsSevere(AgentProblemDto p) => p.Level.ToUpperInvariant() is "ERROR" or "CRIT" || p.Source is "AgentUpdater" or "AgentStateStore" or "Update";

    /// <summary>Bereich in Worten statt des Namens aus dem Log. Der .NET-Agent nennt dort die Klasse, der Agent in Go ein deutsches Wort.</summary>
    public static string Area(string source) => source switch
    {
        "InventoryCollector" or "Inventar" => "Inventarisierung",
        "AgentActionRunner" or "Auftrag" => "Aufträge",
        "RemoteDesktopHost" => "Fernwartung",
        "RemoteChannelHost" or "ShellChannel" or "NetChannel" or "Kanal" or "Netz" => "Fernzugriff",
        "AgentUpdater" or "Update" => "Agent-Update",
        "AgentToolInstaller" or "Programme" => "Zusatzprogramme",
        "UpdateManager" or "Updates" => "Updates",
        "InstallJobs" => "Installation",
        "AgentStateStore" => "Zugangsdaten",
        "OwnComputer" or "LinkHandler" => "VPN",
        "Checks" or "Skripte" or "Dienste" or "Wächter" or "Auslastung" or "Sitzungen" or "Dateibrowser" or "Deinstallation" => source,
        _ => "Agent",
    };
}
