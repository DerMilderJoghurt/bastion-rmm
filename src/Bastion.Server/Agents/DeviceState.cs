using System.Text.Json.Serialization;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Agents;

/// <summary>Wie ernst es ist, dass ein Server fehlt.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OfflineLevel>))]
public enum OfflineLevel { None, Warning, Fault }

/// <summary>Fristen, nach denen ein fehlender Server zur Warnung und zur Störung wird (Einstellungen, Überwachung).</summary>
/// <param name="ServerStart">Direkt nach einem Start von Bastion bekommen die Agents dieselben Fristen, um sich wieder zu verbinden.</param>
public sealed record OfflineRules(TimeSpan WarnAfter, TimeSpan FaultAfter, DateTimeOffset ServerStart);

/// <summary>
/// Verbindungsstatus eines Geräts für die Anzeige (ab 0.47.0). Kontrolliert heruntergefahrene Geräte sind in Ordnung,
/// ein überwachter Server ohne diese Ankündigung ist nach den Fristen in <see cref="OfflineRules"/> eine Warnung bzw. Störung.
/// </summary>
/// <param name="Key">online, offline, down, restarting, removed oder unknown (nur Netzwerkgeräte); zugleich die CSS-Klasse.</param>
/// <param name="Since">Letzter Kontakt bzw. Zeitpunkt der Ankündigung.</param>
/// <param name="Note">Eigene Erklärung statt der üblichen.</param>
public sealed record DeviceState(string Key, string Label, OfflineLevel Level, DateTimeOffset? Since, string? Note = null)
{
    public bool Fault => Level == OfflineLevel.Fault;
    public bool Warning => Level == OfflineLevel.Warning;

    /// <summary>Zweites Badge neben „Offline“; null, wenn es keins gibt.</summary>
    public string? LevelLabel => Level switch { OfflineLevel.Fault => "Störung", OfflineLevel.Warning => "Warnung", _ => null };

    public static DeviceState For(AgentEntity a, bool online, bool maintenance, DateTimeOffset now, OfflineRules rules)
    {
        if (online) return new("online", "Online", OfflineLevel.None, a.LastSeenUtc);
        if (a.ShutdownKind == ShutdownKind.Removed) return new("removed", "Agent deinstalliert", OfflineLevel.None, a.ShutdownUtc);
        if (a.ShutdownKind == ShutdownKind.Shutdown) return new("down", "Heruntergefahren", OfflineLevel.None, a.ShutdownUtc);
        if (a.ShutdownKind == ShutdownKind.Restart && now - a.ShutdownUtc < rules.WarnAfter) return new("restarting", "Startet neu", OfflineLevel.None, a.ShutdownUtc);
        var level = OfflineLevel.None;
        if (a.EffectiveDeviceType == "Server" && a.OfflineMonitoring && !maintenance && a.RemovalRequestedUtc is null && a.LastSeenUtc is { } seen)
        {
            var missing = now - (seen > rules.ServerStart ? seen : rules.ServerStart);
            level = missing >= rules.FaultAfter ? OfflineLevel.Fault : missing >= rules.WarnAfter ? OfflineLevel.Warning : OfflineLevel.None;
        }
        return new("offline", "Offline", level, a.LastSeenUtc);
    }

    /// <summary>Erklärung für den Hinweis am Status; null, wenn der Status für sich spricht.</summary>
    public string? Hint => Note ?? (Since is not { } since ? null : Key switch
    {
        "down" => $"Kontrolliert heruntergefahren am {Time(since)}",
        "removed" => $"Agent am Gerät deinstalliert am {Time(since)}",
        "restarting" => $"Neustart angekündigt am {Time(since)}",
        "offline" when Level != OfflineLevel.None => $"Ohne Ankündigung nicht mehr erreichbar, letzter Kontakt {Time(since)}",
        "offline" => $"Letzter Kontakt {Time(since)}",
        _ => null,
    });

    private static string Time(DateTimeOffset t) => t.ToLocalTime().ToString("dd.MM.yyyy, HH:mm");
}
