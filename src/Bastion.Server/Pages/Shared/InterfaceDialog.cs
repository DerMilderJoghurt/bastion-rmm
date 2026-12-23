using Bastion.Server.Agents;

namespace Bastion.Server.Pages.Shared;

/// <summary>Dialog für die eigene Regel eines Kunden, Standorts, Geräts oder einer Zuweisung (ab 0.64.0).</summary>
/// <param name="Own">Eigene Regel, null = erbt.</param>
/// <param name="Inherited">Was ohne eigene Regel gilt und woher es kommt.</param>
/// <param name="Hint">Zusatz, zum Beispiel dass der Agent das Fenster noch nicht kann.</param>
public sealed record InterfaceDialog(string Scope, Guid Id, string Name, InterfaceRule? Own, InterfaceSource Inherited, string Back, string? Hint = null)
{
    public static InterfaceDialog ForDevice(Data.AgentEntity device, InterfaceSource inherited)
        => new("device", device.Id, device.Hostname, InterfaceRule.Parse(device.AgentInterfaceJson), inherited, $"/devices/{device.Id}",
            InterfaceSettings.CanShow(device) ? null : device.OsPlatform switch
            {
                "macos" => $"Auf diesem Mac braucht das Fenster Agent {AgentFeatures.InterfaceMacMinVersion}.",
                "windows" when device.Architecture == "x64" => $"Auf diesem Gerät braucht das Fenster Agent {AgentFeatures.InterfaceMinVersion}.",
                "linux" when AgentFeatures.Supports(device.AgentVersion, AgentFeatures.InterfaceLinuxMinVersion) => "Auf diesem Gerät gibt es keine grafische Oberfläche, das Fenster hätte dort nichts zu zeigen.",
                "linux" => $"Unter Linux braucht das Fenster Agent {AgentFeatures.InterfaceLinuxMinVersion} und eine grafische Oberfläche.",
                _ => "Das Agent-Fenster gibt es für Windows (x64), Mac und Linux mit grafischer Oberfläche, auf diesem Gerät also nicht.",
            });
}
