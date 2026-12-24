using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;

namespace Bastion.Server.NetworkDevices;

/// <summary>Eingaben aus dem Dialog „Netzwerkgerät hinzufügen“ und „bearbeiten“.</summary>
public sealed partial class NetworkDeviceInput
{
    public const int DefaultWebPort = 443, DefaultRefresh = 15, MinRefresh = 5, MaxRefresh = 1440, MinPassword = 8;

    public Guid? Customer { get; set; }
    public Guid? Site { get; set; }
    public Guid? Monitor { get; set; }
    public string? Name { get; set; }
    public string? Host { get; set; }
    public string? Kind { get; set; }
    public int? WebPort { get; set; }
    public string? WebScheme { get; set; }
    public bool Ping { get; set; }
    public bool Snmp { get; set; }
    public bool Tr064 { get; set; }
    public string? SnmpVersion { get; set; }
    public int? SnmpPort { get; set; }
    public string? Community { get; set; }
    public string? SnmpUser { get; set; }
    public string? SnmpLevel { get; set; }
    public string? SnmpAuth { get; set; }
    public string? AuthPassword { get; set; }
    public string? SnmpPrivacy { get; set; }
    public string? PrivacyPassword { get; set; }
    public string? Tr064User { get; set; }
    public string? Tr064Password { get; set; }
    public bool AutoRefresh { get; set; }
    public int? RefreshMinutes { get; set; }
    public int? SnmpWalkMax { get; set; }
    public bool SnmpWalkVendor { get; set; }

    [GeneratedRegex(@"^(?=.{1,253}$)[a-z0-9_]([a-z0-9_-]{0,61}[a-z0-9_])?(\.[a-z0-9_]([a-z0-9_-]{0,61}[a-z0-9_])?)*\.?$", RegexOptions.IgnoreCase)]
    private static partial Regex HostName();

    /// <summary>IPv4-Adresse in Normalform oder ein Name. null = beides nicht.</summary>
    public static string? NormalizeHost(string? text)
    {
        var host = text?.Trim() ?? "";
        if (IPAddress.TryParse(host, out var ip) && host.Count(c => c == '.') == 3)
            return ip.AddressFamily == AddressFamily.InterNetwork && !ip.Equals(IPAddress.Any) && !IPAddress.IsLoopback(ip) && ip.GetAddressBytes()[0] < 224 ? ip.ToString() : null;
        // Nur Ziffern und Punkte, aber keine Adresse: ein Tippfehler, kein Name.
        return host.Length > 0 && !host.All(c => char.IsDigit(c) || c == '.') && HostName().IsMatch(host) && !host.TrimEnd('.').Equals("localhost", StringComparison.OrdinalIgnoreCase) ? host.TrimEnd('.').ToLowerInvariant() : null;
    }

    /// <summary>
    /// Überträgt die Eingaben. Leere Kennwortfelder lassen den gespeicherten Wert stehen, solange das Ziel gleich bleibt: Sonst ließe sich ein
    /// Kennwort, das niemand mehr sehen darf, an eine selbst gewählte Adresse schicken. Der Aufrufer trägt den Kunden danach ein.
    /// </summary>
    /// <returns>Fehlertext oder null.</returns>
    public string? Apply(NetworkDeviceEntity d, DeviceSecrets old, out DeviceSecrets secrets)
    {
        secrets = old;
        var name = Validation.Clean(Name, 255);
        if (name.Length == 0) return "Bitte einen Namen angeben.";
        if (NormalizeHost(Host) is not { } host) return "Bitte eine IPv4-Adresse oder einen Hostnamen angeben, ohne http:// und ohne Port.";
        if ((WebPort ?? DefaultWebPort) is < 1 or > 65535) return "Der Web-UI-Port muss zwischen 1 und 65535 liegen.";
        var kept = host == d.Host && Customer == d.CustomerId ? old : new DeviceSecrets();
        var version = SnmpOptions.Versions.Contains(SnmpVersion) ? SnmpVersion! : SnmpOptions.V2;
        var level = SnmpOptions.Levels.Contains(SnmpLevel) ? SnmpLevel! : SnmpOptions.AuthPriv;
        var user = Validation.Clean(SnmpUser, 64);
        var (community, auth, privacy, router) = (Pick(Community, kept.Community), Pick(AuthPassword, kept.AuthPassword), Pick(PrivacyPassword, kept.PrivacyPassword), Pick(Tr064Password, kept.Tr064Password));
        if (Snmp)
        {
            if ((SnmpPort ?? SnmpOptions.DefaultPort) is < 1 or > 65535) return "Der SNMP-Port muss zwischen 1 und 65535 liegen.";
            if (version != SnmpOptions.V3) { if (community is null) return "Bitte die Community angeben."; }
            else if (user.Length == 0) return "Bitte den SNMP-Benutzer angeben.";
            else if (level != SnmpOptions.NoAuth && (auth?.Length ?? 0) < MinPassword) return $"Das Passwort für die Anmeldung braucht bei SNMP v3 mindestens {MinPassword} Zeichen.";
            else if (level == SnmpOptions.AuthPriv && (privacy?.Length ?? 0) < MinPassword) return $"Das Passwort für die Verschlüsselung braucht bei SNMP v3 mindestens {MinPassword} Zeichen.";
            if (AutoRefresh && (RefreshMinutes ?? DefaultRefresh) is < MinRefresh or > MaxRefresh) return $"Das Intervall muss zwischen {MinRefresh} und {MaxRefresh} Minuten liegen.";
            if ((SnmpWalkMax ?? SnmpTypes.DefaultCount) is < SnmpTypes.MinCount or > SnmpTypes.MaxCount) return $"Die Walk-Grenze muss zwischen {Numbers.De(SnmpTypes.MinCount)} und {Numbers.De(SnmpTypes.MaxCount)} Werten liegen.";
        }
        if (new[] { community, auth, privacy, router }.Any(x => x?.Length > 256)) return "Kennwörter dürfen höchstens 256 Zeichen lang sein.";

        if (host != d.Host)
        {
            // Anderes Ziel: Was bisher bekannt war, gehört zu einem anderen Gerät.
            (d.Online, d.Failures, d.CheckedUtc, d.LastSeenUtc, d.PingMs, d.Problem) = (null, 0, null, null, null, null);
            (d.Ip, d.Mac, d.DataJson, d.DataUtc) = (null, null, null, null);
        }
        (d.Name, d.Host, d.Kind) = (name, host, NetworkDeviceKinds.Find(Kind).Key);
        (d.WebPort, d.WebScheme) = (WebPort ?? DefaultWebPort, WebScheme is "http" or "https" ? WebScheme : "auto");
        (d.Ping, d.Snmp, d.Tr064) = (Ping, Snmp, Tr064);
        (d.SnmpVersion, d.SnmpPort, d.SnmpUser, d.SnmpLevel) = (version, SnmpPort is > 0 and <= 65535 ? SnmpPort.Value : SnmpOptions.DefaultPort, user, level);
        d.SnmpAuth = SnmpOptions.AuthMethods.Contains(SnmpAuth) ? SnmpAuth! : SnmpOptions.AuthMethods[0];
        d.SnmpPrivacy = SnmpOptions.PrivacyMethods.Contains(SnmpPrivacy) ? SnmpPrivacy! : SnmpOptions.PrivacyMethods[0];
        d.Tr064User = Validation.Clean(Tr064User, 64);
        (d.AutoRefresh, d.RefreshMinutes) = (AutoRefresh, Math.Clamp(RefreshMinutes ?? DefaultRefresh, MinRefresh, MaxRefresh));
        (d.SnmpWalkMax, d.SnmpWalkVendor) = (Math.Clamp(SnmpWalkMax ?? SnmpTypes.DefaultCount, SnmpTypes.MinCount, SnmpTypes.MaxCount), SnmpWalkVendor);
        // Nach einer Änderung gleich neu lesen.
        (d.Problem, d.RefreshedUtc) = (null, null);
        // Was nicht mehr gebraucht wird, bleibt auch nicht gespeichert.
        var v3 = Snmp && version == SnmpOptions.V3;
        secrets = new(Snmp && !v3 ? community : null, v3 && level != SnmpOptions.NoAuth ? auth : null, v3 && level == SnmpOptions.AuthPriv ? privacy : null, Tr064 ? router : null);
        return null;
    }

    private static string? Pick(string? entered, string? stored) => string.IsNullOrEmpty(entered) ? stored : entered;

    /// <summary>Adresse der Weboberfläche. „Automatisch“ heißt http bei 80 und 8080, sonst https.</summary>
    public static string WebUrl(NetworkDeviceEntity d, string? host = null)
    {
        var scheme = d.WebScheme is "http" or "https" ? d.WebScheme : d.WebPort is 80 or 8080 ? "http" : "https";
        return $"{scheme}://{host ?? d.Host}{(d.WebPort == (scheme == "http" ? 80 : 443) ? "" : ":" + d.WebPort)}";
    }
}
