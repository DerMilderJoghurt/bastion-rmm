using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Credentials;

/// <summary>Was ein Zugang sein darf und für welche Geräte er gilt.</summary>
public static class CredentialRules
{
    public const string All = "all", Domain = "domain", Local = "local";
    public const string Customer = "customer", Site = "site", Device = "device";
    public static readonly IReadOnlyList<int> RemindChoices = [7, 14, 30, 60, 90];

    public static string ScopeOf(CredentialEntity c) => c.CustomerId is not null ? Customer : c.SiteId is not null ? Site : Device;

    /// <summary>Windows meldet ohne Domäne den Namen der Arbeitsgruppe, eine Domäne hat immer einen Punkt.</summary>
    public static bool InDomain(AgentEntity a) => a.Domain?.Contains('.') == true;

    /// <summary>Passt ein geerbter Zugang zu diesem Gerät? Was am Gerät selbst steht oder ein festes Ziel hat, gilt immer.</summary>
    public static bool Fits(CredentialEntity c, AgentEntity a) => c.AgentId is not null || c.Host is not null || c.Applies switch { Domain => InDomain(a), Local => !InDomain(a), _ => true };

    public static bool Covers(CredentialEntity c, AgentEntity a, Guid? customer) => c.AgentId is { } own ? own == a.Id : c.SiteId is { } site ? a.SiteId == site : customer is not null && c.CustomerId == customer;

    /// <summary>IPv4-Adressen des Geräts aus dem Inventar, die wahrscheinlichste zuerst.</summary>
    public static IReadOnlyList<string> Addresses(string? networkJson)
    {
        if (string.IsNullOrEmpty(networkJson)) return [];
        try
        {
            return [.. (JsonSerializer.Deserialize<List<NetworkAdapterDto>>(networkJson) ?? []).OrderByDescending(n => n.Up).SelectMany(n => n.IPv4)
                .Where(IsAddress).Where(a => !a.StartsWith("127.", StringComparison.Ordinal) && !a.StartsWith("169.254.", StringComparison.Ordinal)).OrderByDescending(Agents.DeviceOverview.IsPrivateV4).Distinct()];
        }
        catch (JsonException) { return []; }
    }

    /// <summary>Ziel hinter dem Gerät, null = das Gerät selbst.</summary>
    public static string? Behind(CredentialEntity c, IReadOnlyList<string> own) => c.Host is null || own.Contains(c.Host) ? null : c.Host;

    public static bool IsAddress(string text) => IPAddress.TryParse(text, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork && ip.ToString() == text;

    public static string? Problem(CredentialEntity c)
        => c.Kind is not (ConnectModes.Ssh or ConnectModes.Rdp) ? "Bitte SSH oder RDP wählen."
            : c.User.Length == 0 ? "Bitte einen Benutzer angeben."
            : c.User.Length > 104 || c.User.Any(char.IsControl) ? "Der Benutzername ist ungültig."
            : c.Host is { } host && !IsAddress(host) ? "Bitte eine IPv4-Adresse angeben, zum Beispiel 192.168.1.10, oder das Feld leer lassen."
            : c.Port is < 1 or > 65535 ? "Bitte einen Port von 1 bis 65535 angeben."
            : c.Applies is not (All or Domain or Local) ? "Diese Auswahl gibt es nicht."
            : c.RemindDays is < 0 or > 365 ? "Bitte 0 bis 365 Tage angeben."
            : c.Domain.Any(ch => char.IsControl(ch) || ch is ' ' or '\\' or '/') ? "Die Domäne ist ungültig." : null;

    /// <summary>So heißt der Zugang in Listen, Protokoll und Hinweisen.</summary>
    public static string Title(CredentialEntity c) => c.Name.Length > 0 ? $"{c.Name} ({Account(c)})" : Account(c);
    public static string Account(CredentialEntity c) => c.Domain.Length > 0 ? $"{c.Domain}\\{c.User}" : c.User;

    /// <summary>Tage bis zum Ablauf, null = läuft nicht ab.</summary>
    public static int? DaysLeft(CredentialEntity c, DateOnly today) => c.ExpiresOn is { } end ? end.DayNumber - today.DayNumber : null;
}
