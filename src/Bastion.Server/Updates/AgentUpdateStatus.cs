using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Updates;

/// <summary>Letzte Meldung eines Agents zu seinem Update (ab 0.59.0), gespeichert als JSON am Gerät.</summary>
public sealed record AgentUpdateStatus(string Version, string Stage, string? Message, DateTimeOffset Utc)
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

    /// <summary>Anzeige für ein Gerät: Farbe, Text und Erklärung.</summary>
    public static (string Style, string Text, string? Hint) Show(string? target, AgentUpdateStatus? last, bool online, DateTimeOffset now)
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
        return online ? ("warn", "Ausstehend", "Kommt spätestens mit dem nächsten stündlichen Inventar.") : ("", "Wartet auf Gerät", "Das Gerät ist offline und aktualisiert sich nach dem nächsten Verbinden.");
    }
}
