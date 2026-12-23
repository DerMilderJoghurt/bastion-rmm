using Bastion.Server.Agents;
using Bastion.Server.Remote;

namespace Bastion.Server.Pages.Shared;

/// <summary>Dialog für die Fernwartungs-Regel eines Kunden, Standorts, Geräts oder einer Zuweisung (ab 0.65.0).</summary>
/// <param name="Own">Eigene Regel, null = erbt.</param>
/// <param name="Inherited">Was ohne eigene Regel gilt und woher es kommt.</param>
/// <param name="SameAsRustDesk">Ob gefragt wird, bestimmt gerade RustDesk.</param>
public sealed record RemoteDialog(string Scope, Guid Id, string Name, RemoteRule? Own, RemoteSource Inherited, string Back, bool SameAsRustDesk, string? Hint = null)
{
    public static RemoteDialog ForDevice(Data.AgentEntity device, RemoteSource inherited, bool sameAsRustDesk)
        => new("device", device.Id, device.Hostname, RemoteRule.Parse(device.RemoteRuleJson), inherited, $"/devices/{device.Id}", sameAsRustDesk,
            RemoteRules.Supports(device) ? null : $"Frage und Meldung brauchen auf diesem Gerät Agent {AgentFeatures.RemoteUnixMinVersion}. Bis dahin lässt sich mit „Mit Abfrage“ keine Fernwartung starten.");
}
