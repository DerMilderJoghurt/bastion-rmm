namespace Bastion.Server.Data;

/// <summary>
/// Gerät ohne Agent, zum Beispiel Switch, NAS oder Drucker (ab 0.66.0). Ein Gerät mit Agent beim selben Kunden fragt es ab
/// (<see cref="MonitorId"/>). Steht bewusst nicht in der Tabelle der Agents, damit nichts, was einen Agent braucht, darauf losgeht.
/// </summary>
public sealed class NetworkDeviceEntity
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public CustomerEntity? Customer { get; set; }
    public Guid? SiteId { get; set; }
    public SiteEntity? Site { get; set; }
    public string Name { get; set; } = "";
    /// <summary>IPv4-Adresse oder Name, so wie ihn das überwachende Gerät auflöst.</summary>
    public string Host { get; set; } = "";
    /// <summary>Siehe NetworkDeviceKinds.</summary>
    public string Kind { get; set; } = "";
    public Guid? MonitorId { get; set; }
    public AgentEntity? Monitor { get; set; }
    public int WebPort { get; set; }
    /// <summary>auto, http oder https.</summary>
    public string WebScheme { get; set; } = "auto";

    public bool Ping { get; set; }
    public bool Snmp { get; set; }
    public bool Tr064 { get; set; }
    public string SnmpVersion { get; set; } = "";
    public int SnmpPort { get; set; }
    public string SnmpUser { get; set; } = "";
    public string SnmpLevel { get; set; } = "";
    public string SnmpAuth { get; set; } = "";
    public string SnmpPrivacy { get; set; } = "";
    public string Tr064User { get; set; } = "";
    /// <summary>Community und Kennwörter als JSON, mit den Schlüsseln des Servers verschlüsselt (NetworkDeviceSecrets).</summary>
    public string? Secrets { get; set; }
    /// <summary>Systeminformationen und Schnittstellen von selbst lesen.</summary>
    public bool AutoRefresh { get; set; }
    public int RefreshMinutes { get; set; }
    /// <summary>Vorgaben für „Alle SNMP-Werte lesen“ (ab 0.71.0): höchstens so viele Werte, auch den Baum des Herstellers.</summary>
    public int SnmpWalkMax { get; set; } = Bastion.Shared.Contracts.SnmpTypes.DefaultCount;
    public bool SnmpWalkVendor { get; set; } = true;

    /// <summary>Alarm und Zählung im Cockpit, wenn es nicht mehr antwortet (ab 0.76.1). Gilt auch für den automatischen Ping-Check.</summary>
    public bool OfflineMonitoring { get; set; } = true;

    // ---- Ergebnis der letzten Abfragen ----
    /// <summary>null = noch nie geprüft.</summary>
    public bool? Online { get; set; }
    /// <summary>Prüfungen in Folge ohne Antwort.</summary>
    public int Failures { get; set; }
    public DateTimeOffset? CheckedUtc { get; set; }
    public DateTimeOffset? LastSeenUtc { get; set; }
    public double? PingMs { get; set; }
    /// <summary>Warum SNMP, TR-064 oder die ganze Prüfung nicht geht, null = alles in Ordnung.</summary>
    public string? Problem { get; set; }
    public string? Ip { get; set; }
    public string? Mac { get; set; }
    /// <summary>Letztes vollständiges Ergebnis (NetworkDeviceData).</summary>
    public string? DataJson { get; set; }
    public DateTimeOffset? DataUtc { get; set; }
    /// <summary>Letzter Versuch, auch ein gescheiterter.</summary>
    public DateTimeOffset? RefreshedUtc { get; set; }

    public string Notes { get; set; } = "";
    /// <summary>Eigene Regel für die Fernwartung als JSON (<see cref="Remote.RemoteRule"/>; ab 0.70.3), null = erbt.</summary>
    public string? RemoteRuleJson { get; set; }
    public List<string> Tags { get; set; } = [];
    public DateTimeOffset CreatedUtc { get; set; }
}

/// <summary>Netzwerkverkehr zwischen zwei Abfragen, eine Zeile je Abfrage.</summary>
public sealed class NetworkDeviceSampleEntity
{
    public Guid DeviceId { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    /// <summary>Liste von [Nummer der Schnittstelle, eingehend, ausgehend] in Bit pro Sekunde.</summary>
    public string RatesJson { get; set; } = "";
}
