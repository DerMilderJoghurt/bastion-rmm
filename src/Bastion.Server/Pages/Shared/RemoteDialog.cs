using Bastion.Server.Agents;
using Bastion.Server.Remote;

namespace Bastion.Server.Pages.Shared;

/// <summary>Dialog für die Fernwartungs-Regel eines Kunden, Standorts, Geräts, Netzwerkgeräts oder einer Zuweisung (ab 0.65.0).</summary>
/// <param name="Own">Eigene Regel, null = erbt.</param>
/// <param name="Inherited">Was ohne eigene Regel gilt und woher es kommt.</param>
/// <param name="SameAsRustDesk">Ob gefragt wird, bestimmt gerade RustDesk.</param>
public sealed record RemoteDialog(string Scope, Guid Id, string Name, RemoteRule? Own, RemoteSource Inherited, string Back, bool SameAsRustDesk, string? Hint = null)
{
    /// <summary>Gerätearten, die der Dialog zeigt. Bei Kunden und Standorten alle.</summary>
    public string Groups { get; init; } = "wsn";


    public static RemoteDialog ForDevice(Data.AgentEntity device, RemoteSource inherited, bool sameAsRustDesk)
        => new("device", device.Id, device.Hostname, RemoteRule.Parse(device.RemoteRuleJson), inherited, $"/devices/{device.Id}", sameAsRustDesk,
            RemoteRules.Supports(device) || !AgentFeatures.HasRemoteDesktop(device) ? null : $"Frage und Meldung brauchen auf diesem Gerät Agent {AgentFeatures.RemoteUnixMinVersion}. Bis dahin lässt sich mit „Mit Abfrage“ keine Fernwartung starten.")
        { Groups = RemoteFunctions.GroupOf(device).ToString() };

    public static RemoteDialog ForNetworkDevice(Data.NetworkDeviceEntity device, RemoteSource inherited, bool sameAsRustDesk)
        => new("network", device.Id, device.Name, RemoteRule.Parse(device.RemoteRuleJson), inherited, $"/network-devices/{device.Id}", sameAsRustDesk) { Groups = RemoteFunctions.NetworkDevice.ToString() };
}
