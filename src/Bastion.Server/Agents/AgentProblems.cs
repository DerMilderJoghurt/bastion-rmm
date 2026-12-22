using Bastion.Shared.Contracts;

namespace Bastion.Server.Agents;

/// <summary>Welche gemeldeten Fehler des Agents gerade noch bestehen und wie ernst sie sind (ab 0.49.0).</summary>
public static class AgentProblems
{
    /// <summary>Ab dieser Version zählt der Agent eine Stunde lang und streicht Erledigtes selbst; ältere sammeln 24 Stunden.</summary>
    public const string HourlyVersion = "0.48.0";

    public static IReadOnlyList<AgentProblemDto> Current(AgentHealthDto? health, DateTimeOffset now)
        => health?.Problems?.Where(p => now - p.LastUtc <= AgentProblemDto.CurrentFor
            // Den Bericht schickt der Agent über die Verbindung: Kommt er an, sind Verbindungsfehler darin schon behoben.
            && p.Source != "AgentConnectionService").ToList() ?? [];

    /// <summary>Teile des Inventars, die der Server nicht speichern konnte (ab 0.52.1), stehen vor den Meldungen des Agents.</summary>
    internal static IEnumerable<AgentProblemDto> WithFailed(IReadOnlyList<AgentProblemDto>? reported, IReadOnlyCollection<string> failed, DateTimeOffset now)
        => failed.Count == 0 ? reported ?? []
            : [new AgentProblemDto("WARN", "InventoryCollector", $"Vom Server nicht gespeichert: {string.Join(", ", failed)}. Der Grund steht im Server-Log.", 1, now), .. reported ?? []];

    /// <summary>Wesentliches fällt aus: Der Agent ist gestört. Sonst ist er nur beeinträchtigt.</summary>
    public static bool IsSevere(AgentProblemDto p) => p.Level is "ERROR" or "CRIT" || p.Source is "AgentUpdater" or "AgentStateStore";

    /// <summary>Bereich in Worten statt des Klassennamens aus dem Log.</summary>
    public static string Area(string source) => source switch
    {
        "InventoryCollector" => "Inventarisierung",
        "AgentActionRunner" => "Aufträge",
        "RemoteDesktopHost" => "Fernwartung",
        "RemoteChannelHost" or "ShellChannel" or "NetChannel" => "Fernzugriff",
        "AgentUpdater" => "Agent-Update",
        "AgentToolInstaller" => "Zusatzprogramme",
        "UpdateManager" => "Updates",
        "InstallJobs" => "Installation",
        "AgentStateStore" => "Zugangsdaten",
        "OwnComputer" or "LinkHandler" => "VPN",
        _ => "Agent",
    };
}
