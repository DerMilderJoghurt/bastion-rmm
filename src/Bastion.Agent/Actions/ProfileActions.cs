using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Agent.Platform;
using Bastion.Agent.Platform.Inventory;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Benutzerprofile unter Windows löschen (ab 0.79.0). Das macht Windows selbst über Win32_UserProfile: Es entfernt Ordner und Registrierung zusammen,
/// ein nur gelöschter Ordner hinterließe ein kaputtes Profil. Das Konto des Benutzers bleibt.
/// </summary>
internal static class ProfileActions
{
    public static AgentActionResult Run(string op, string data)
    {
        if (op != "delete") return new(false, "Diese Aktion kennt der Agent nicht.");
        if (!OperatingSystem.IsWindows()) return new(false, "Benutzerprofile löscht Bastion nur unter Windows.");
        var o = JsonNode.Parse(data) as JsonObject ?? throw new JsonException();
        static string Of(System.Text.Json.Nodes.JsonNode? n) => n?.ToString() ?? "";
        return Delete(Of(o["id"]), Of(o["path"]));
    }

    [SupportedOSPlatform("windows")]
    internal static AgentActionResult Delete(string sid, string path)
    {
        // Nur die SIDs echter Benutzer, damit fallen SYSTEM, die Dienstkonten und das Standardprofil weg.
        if (!UserHives.IsPerson(sid)) return new(false, "Das ist kein Profil eines Benutzers.");
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        if (identity.User?.Value == sid) return new(false, "Unter diesem Konto läuft der Agent.");
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(WindowsSystem.Cim), new ObjectQuery($"SELECT * FROM Win32_UserProfile WHERE SID = '{sid}'"));
            using var found = searcher.Get();
            foreach (var item in found)
                using (var profile = (ManagementObject)item)
                {
                    var folder = profile.Text("LocalPath") ?? "";
                    if (!string.Equals(folder, path, StringComparison.OrdinalIgnoreCase)) return new(false, "Das Profil hat inzwischen einen anderen Ordner. Bitte neu abfragen.");
                    if (profile.Text("Special") == "True") return new(false, "Dieses Profil gehört zu Windows.");
                    if (profile.Text("Loaded") == "True") return new(false, "Der Benutzer ist angemeldet oder ein Dienst läuft unter dem Konto. Bitte erst abmelden.");
                    profile.Delete(new DeleteOptions { Timeout = TimeSpan.FromMinutes(10) });
                    Areas.Forget(folder);
                    return new(true, Directory.Exists(folder) ? "Profil gelöscht. Einzelne Dateien im Ordner waren gesperrt und liegen noch da." : "Profil gelöscht.");
                }
            return new(false, "Dieses Profil gibt es nicht mehr.");
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException) { return new(false, "Windows hat das Löschen abgelehnt: " + ex.Message.Trim()); }
    }
}
