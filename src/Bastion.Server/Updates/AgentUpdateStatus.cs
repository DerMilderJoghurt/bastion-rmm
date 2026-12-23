using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Updates;

/// <summary>Letzte Meldung eines Agents zu seinem Update (ab 0.59.0), gespeichert als JSON am Gerät.</summary>
/// <param name="RestartUtc">Der Server hat den Agent deswegen neu gestartet (ab 0.68.8). Gilt für alle Versuche mit derselben Version.</param>
public sealed record AgentUpdateStatus(string Version, string Stage, string? Message, DateTimeOffset Utc, DateTimeOffset? RestartUtc = null)
{
    /// <summary>Kommt so lange nichts Neues, läuft das Update nicht mehr.</summary>
    private static readonly TimeSpan Stale = TimeSpan.FromMinutes(15);

    public static AgentUpdateStatus? Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<AgentUpdateStatus>(json); }
        catch (JsonException) { return null; }
    }

    public string ToJson() => JsonSerializer.Serialize(this);

    public bool Failed => Stage is AgentUpdateStage.Failed or AgentUpdateStage.RolledBack;

    /// <summary>
    /// Der Agent hat mit einer neueren Version angefangen und sich dann nicht mehr gemeldet. Agents ab 0.72.0 brechen von selbst ab und bekommen dafür länger Zeit.
    /// </summary>
    public static AgentUpdateStatus? StuckFor(string? json, string? agentVersion, DateTimeOffset now)
        => Parse(json) is { Stage: AgentUpdateStage.Downloading or AgentUpdateStage.Testing or AgentUpdateStage.Installing } last
           && now - last.Utc >= (AgentFeatures.Supports(agentVersion, AgentFeatures.AgentRestartMinVersion) ? TimeSpan.FromMinutes(45) : TimeSpan.FromMinutes(20))
           && UpdateSignature.IsValidVersion(agentVersion) && UpdateSignature.IsValidVersion(last.Version) && UpdateSignature.CompareVersions(last.Version, agentVersion!) > 0 ? last : null;

    public static AgentUpdateStatus? StuckFor(AgentEntity agent, DateTimeOffset now) => StuckFor(agent.AgentUpdateJson, agent.AgentVersion, now);

    /// <summary>Hängt, obwohl der Server den Agent schon neu gestartet hat: Jetzt muss jemand nachsehen.</summary>
    public static AgentUpdateStatus? BlockedFor(string? json, string? agentVersion, DateTimeOffset now)
        => StuckFor(json, agentVersion, now) is { RestartUtc: { } at } last && now - at >= TimeSpan.FromMinutes(5) ? last : null;

    /// <summary>Anzeige für ein Gerät: Farbe, Text und Erklärung.</summary>
    public static (string Style, string Text, string? Hint) Show(string? target, AgentUpdateStatus? last, bool online, DateTimeOffset now, bool stuck = false)
    {
        if (target is null) return ("ok", "Aktuell", null);
        if (last?.Version == target)
        {
            if (last.Failed) return ("bad", last.Stage == AgentUpdateStage.RolledBack ? "Zurückgesetzt" : "Fehlgeschlagen", last.Message);
            if (now - last.Utc < Stale)
                return ("info", last.Stage switch
                {
                    AgentUpdateStage.Downloading => "Lädt",
                    AgentUpdateStage.Testing => "Testet Verbindung",
                    _ => "Wechselt",
                }, null);
        }
        if (online && stuck) return ("bad", "Hängt", last?.RestartUtc is { } at ? $"Bastion hat den Agent am {at.ToLocalTime():dd.MM. 'um' HH:mm} neu gestartet, das hat nicht geholfen."
            : "Bastion startet den Agent gleich neu, sobald dort niemand über Bastion arbeitet.");
        return online ? ("warn", "Ausstehend", "Kommt spätestens mit dem nächsten Inventar.") : ("", "Wartet auf Gerät", "Das Gerät ist offline und aktualisiert sich nach dem nächsten Verbinden.");
    }
}
