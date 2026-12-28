namespace Bastion.Server.Data;

/// <summary>
/// Gerät ohne Agent, zum Beispiel Switch, NAS oder Drucker (ab 0.66.0). Ein Gerät mit Agent beim selben Kunden fragt es ab
/// (<see cref="MonitorId"/>). Steht bewusst nicht in der Tabelle der Agents, damit nichts, was einen Agent braucht, darauf losgeht.
/// </summary>
public sealed class NetworkDeviceEntity : Customers.IMaintainable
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
    /// <summary>Per SSH auslesen (ab 0.83.0).</summary>
    public bool Ssh { get; set; }
    public int SshPort { get; set; } = Bastion.Shared.Contracts.SshSteps.DefaultPort;
    public string SshUser { get; set; } = "";
    /// <summary>Betriebssystem am Gerät (NetworkDevices.Ssh.SshSystems), leer = Bastion erkennt es selbst.</summary>
    public string SshSystem { get; set; } = "";
    /// <summary>Auch Verfahren, die als unsicher gelten. Manche alten Switches können nichts anderes.</summary>
    public bool SshOldMethods { get; set; }
    /// <summary>Schlüssel des Geräts als „Art SHA256:Fingerabdruck“, gemerkt bei der ersten Anmeldung. Zeigt es später einen anderen, meldet sich niemand mehr an.</summary>
    public string? SshHostKey { get; set; }
    /// <summary>REST-Schnittstelle von RouterOS (ab 0.83.0). Sie darf zugleich mit SNMP und SSH an sein.</summary>
    public bool Rest { get; set; }
    public int RestPort { get; set; } = 443;
    public bool RestTls { get; set; } = true;
    public string RestUser { get; set; } = "";
    /// <summary>Fingerabdruck des Zertifikats, gemerkt beim ersten Mal.</summary>
    public string? RestCertificate { get; set; }
    /// <summary>ESXi-Host oder vCenter (ab 0.105.0).</summary>
    public bool Vmware { get; set; }
    public int VmwarePort { get; set; } = 443;
    public string VmwareUser { get; set; } = "";
    /// <summary>Fingerabdruck des Zertifikats, gemerkt beim ersten Mal.</summary>
    public string? VmwareCertificate { get; set; }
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
    /// <summary>Warum SNMP, TR-064, SSH, VMware oder die ganze Prüfung nicht geht, null = alles in Ordnung.</summary>
    public string? Problem { get; set; }
    public string? Ip { get; set; }
    public string? Mac { get; set; }
    /// <summary>Letztes vollständiges Ergebnis (NetworkDeviceData).</summary>
    public string? DataJson { get; set; }
    public DateTimeOffset? DataUtc { get; set; }
    /// <summary>Letzter Versuch, auch ein gescheiterter.</summary>
    public DateTimeOffset? RefreshedUtc { get; set; }

    /// <summary>Hängt an diesem Gerät (ab 0.83.0), siehe <see cref="Topology.Dependencies"/>. null = von selbst.</summary>
    public Guid? DependsOnId { get; set; }
    /// <summary>Wartungsmodus wie bei Geräten mit Agent (ab 0.83.0).</summary>
    public DateTimeOffset? MaintenanceUntilUtc { get; set; }
    public string? MaintenanceNote { get; set; }
    public string? MaintenanceBy { get; set; }
    public DateTimeOffset? MaintenanceSetUtc { get; set; }
    /// <summary>Checks laufen in dieser Wartung nicht (ab 0.97.2).</summary>
    public bool MaintenancePaused { get; set; }
    /// <summary>Fenster, aus dem die Wartung kommt (ab 0.97.2).</summary>
    public Guid? MaintenanceWindowId { get; set; }

    public string Notes { get; set; } = "";
    /// <summary>Eigene Regel für die Fernwartung als JSON (<see cref="Remote.RemoteRule"/>; ab 0.70.3), null = erbt.</summary>
    public string? RemoteRuleJson { get; set; }
    public List<string> Tags { get; set; } = [];
    public DateTimeOffset CreatedUtc { get; set; }
}

/// <summary>Letzter Stand eines ESXi-Hosts oder vCenters (ab 0.105.0).</summary>
public sealed class VmwareEntity
{
    public Guid DeviceId { get; set; }
    public NetworkDeviceEntity? Device { get; set; }
    /// <summary>Tabellen und Angaben wie bei den Serverrollen (ServerServices.Vmware), samt den Alarmen und wer sie bestätigt hat.</summary>
    public string? DataJson { get; set; }
    public DateTimeOffset? AtUtc { get; set; }
    public bool VCenter { get; set; }
    public string? Version { get; set; }
}

/// <summary>Schnittstellen eines Netzwerkgeräts mit Agent (ab 0.83.0), so gespeichert wie bei Geräten ohne Agent.</summary>
public sealed class AgentPortsEntity
{
    public Guid AgentId { get; set; }
    /// <summary>NetworkDevices.NetworkDeviceData.</summary>
    public string DataJson { get; set; } = "";
    public DateTimeOffset DataUtc { get; set; }
}

/// <summary>Wie <see cref="NetworkDeviceSampleEntity"/>, für Geräte mit Agent.</summary>
public sealed class AgentTrafficEntity
{
    public Guid AgentId { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    public string RatesJson { get; set; } = "";
}

/// <summary>Netzwerkverkehr zwischen zwei Abfragen, eine Zeile je Abfrage.</summary>
public sealed class NetworkDeviceSampleEntity
{
    public Guid DeviceId { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    /// <summary>Liste von [Nummer der Schnittstelle, eingehend, ausgehend] in Bit pro Sekunde.</summary>
    public string RatesJson { get; set; } = "";
}
