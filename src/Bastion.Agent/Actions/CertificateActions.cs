using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Bastion.Agent.Platform.Inventory;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Löscht unbenutzte Zertifikate aus dem Speicher von Windows (ab 0.104.0). Den privaten Schlüssel lässt Windows dabei liegen, damit sich das Zertifikat wieder einbauen lässt.</summary>
internal static class CertificateActions
{
    private sealed record Order(string? Thumbprint, string? Store);

    public static AgentActionResult Run(string op, string data, string by)
    {
        if (op != "delete") return new(false, "Diese Aktion kennt der Agent nicht.");
        if (!OperatingSystem.IsWindows()) return new(false, "Das geht nur unter Windows. Hier gehört die Datei dem Programm, das sie angelegt hat.");
        var order = JsonSerializer.Deserialize<Order>(data, JsonSerializerOptions.Web);
        if (order is not { Thumbprint: { Length: 40 } hash } || !hash.All(char.IsAsciiHexDigit) || WindowsSystem.Stores.FirstOrDefault(s => s.Label == order.Store).Name is not { } store) return new(false, "Der Auftrag ist unvollständig.");
        // Seit dem letzten Stand kann es jemand in Benutzung genommen haben.
        if (Refuse(WindowsSystem.Certificates().FirstOrDefault(c => c.Thumbprint.Equals(hash, StringComparison.OrdinalIgnoreCase) && c.Store == order.Store)) is { } why) return new(false, why);
        try
        {
            using var open = new X509Store(store, StoreLocation.LocalMachine);
            open.Open(OpenFlags.ReadWrite | OpenFlags.OpenExistingOnly);
            if (open.Certificates.Find(X509FindType.FindByThumbprint, hash, false) is not [var cert, ..]) return new(false, Gone);
            using (cert) open.Remove(cert);
            VerboseLog.Step("Zertifikate", $"{hash} aus „{order.Store}“ gelöscht von {by}");
            return new(true, "Gelöscht.");
        }
        catch (CryptographicException ex) { return new(false, $"Windows hat das Löschen abgelehnt: {ex.Message.Trim()}"); }
    }

    private const string Gone = "Dieses Zertifikat gibt es hier nicht mehr.";
    /// <returns>null = es darf weg.</returns>
    internal static string? Refuse(CertificateDto? cert) => cert is null ? Gone : cert.Ca == true ? "Es gehört zu einer Zertifizierungsstelle, an ihm hängen andere Zertifikate." : cert.Uses is { Count: > 0 } uses ? $"Es ist noch in Benutzung: {string.Join(", ", uses)}. Wechsle dort zuerst das Zertifikat." : cert.Uses is null ? "Das Gerät kann nicht sicher sagen, ob es jemand benutzt. Deshalb bleibt es stehen." : null;
}
