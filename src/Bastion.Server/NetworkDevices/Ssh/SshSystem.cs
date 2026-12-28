using Bastion.Shared.Contracts;

namespace Bastion.Server.NetworkDevices;

/// <summary>Was Bastion über das Betriebssystem eines per SSH gelesenen Geräts weiß.</summary>
/// <param name="System">Kennung aus <see cref="SshSystems"/>.</param>
/// <param name="Version">Version der Firmware oder des Betriebssystems, mit seinem Namen davor.</param>
public sealed record SshFacts(string System, string? Model = null, string? Version = null, string? Serial = null);

/// <summary>Ausgewertete Antwort eines Geräts, in derselben Form wie die Werte aus SNMP und von Geräten mit Agent.</summary>
/// <param name="Interfaces">null = das Gerät nennt keine.</param>
/// <param name="Vmware">Bei ESXi und vCenter alles, was auf ihrer Seite steht.</param>
/// <param name="Router">Bei RouterOS alle gelesenen Menüs, siehe <see cref="MikroTik.RosCatalog"/>.</param>
public sealed record SshReading(SshFacts Facts, SnmpSystemDto System, IReadOnlyList<SnmpInterfaceDto>? Interfaces, DeviceLoadDto? Load, IReadOnlyDictionary<string, List<Dictionary<string, string>>>? Router = null, ServiceStateDto? Vmware = null);

/// <summary>
/// Weiß, welche Befehle ein Betriebssystem versteht und was ihre Ausgaben bedeuten (ab 0.83.0). Der Agent führt nur aus, darum braucht ein neuer Hersteller kein Agent-Update.
/// Alle Befehle lesen nur.
/// </summary>
public abstract class SshSystem
{
    public abstract string Key { get; }
    /// <summary>Für die Auswahl im Dialog.</summary>
    public abstract string Label { get; }
    /// <summary>Befehle in ein Terminal schreiben. Viele Switches führen einzelne Befehle nicht aus.</summary>
    public virtual bool Terminal => false;
    /// <summary>Befehle einer Abfrage, sie laufen in einer Anmeldung.</summary>
    public abstract IReadOnlyList<SshStep> Steps { get; }

    /// <summary>Verrät schon die Kennung des SSH-Servers, was es ist?</summary>
    public virtual bool KnowsSoftware(string software) => false;
    /// <summary>Erkennt es an Begrüßung und Antworten auf die Probebefehle (<see cref="SshReader"/>).</summary>
    public abstract bool Recognizes(string text);

    /// <param name="results">Ein Ergebnis je Schritt. Was ein Gerät nicht kennt, ist leer oder eine Fehlermeldung.</param>
    /// <returns>null = das ist ein anderes System.</returns>
    public abstract SshReading? Read(IReadOnlyList<SshStepResult> results, DateTimeOffset now);
}

public static class SshSystems
{
    /// <summary>Reihenfolge der Erkennung: Wer am genauesten passt, steht vorne.</summary>
    public static readonly IReadOnlyList<SshSystem> All =
        [new MikroTik.RouterOsSystem(), new CiscoNxosSystem(), new CiscoAsaSystem(), new CiscoIosSystem(), new AristaSystem(), new ArubaCxSystem(), new ProCurveSystem(), new ComwareSystem(), new HuaweiSystem(), new JunosSystem(), new FortinetSystem(), new CiscoBusinessSystem(), new UnixSystem()];

    public static SshSystem? Find(string? key) => string.IsNullOrEmpty(key) ? null : All.FirstOrDefault(s => s.Key == key);
}
