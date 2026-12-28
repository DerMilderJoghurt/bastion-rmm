using System.Globalization;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.ActiveDirectory;

/// <summary>Attribute eines Objekts lesbar machen. Geheimes bleibt auf dem Server, und was der Domäne schaden kann, lässt sich hier nicht ändern.</summary>
internal static class AdDetails
{
    internal sealed record RawAttribute(string Name, string? Syntax, bool Single, bool Fixed, bool Link, List<string>? Values);
    internal sealed record Raw(string Id, string Dn, string Cls, string? Sid, bool IsProtected, DateTimeOffset? Created, DateTimeOffset? Changed, List<string>? Boss, List<RawAttribute>? Attributes);

    /// <summary>Kennwörter, Schlüssel und alles, womit man sie berechnen könnte.</summary>
    internal static bool Secret(string name)
        => name.StartsWith("ms-Mcs-AdmPwd", StringComparison.OrdinalIgnoreCase) || name.StartsWith("msLAPS-", StringComparison.OrdinalIgnoreCase) || name.StartsWith("msFVE-", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("msDS-ManagedPassword", StringComparison.OrdinalIgnoreCase) && !name.EndsWith("Interval", StringComparison.OrdinalIgnoreCase) || name.StartsWith("trustAuth", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("Pwd", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("min", StringComparison.OrdinalIgnoreCase) || name.EndsWith("Password", StringComparison.OrdinalIgnoreCase) || name.EndsWith("PwdHistory", StringComparison.OrdinalIgnoreCase)
            || Hidden.Contains(name);
    private static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "supplementalCredentials", "msDS-KeyCredentialLink", "msDS-ExecuteScriptPassword", "currentValue", "priorValue", "unixUserPassword", "msTPM-OwnerInformation", "msTPM-OwnerInformationTemp", "msPKI-AccountCredentials", "msPKIAccountCredentials", "msPKIDPAPIMasterKeys",
    };

    /// <summary>
    /// Was sich im Reiter „Attribute“ nicht ändern lässt: Damit ließen sich Rechte erschleichen oder das Objekt unbrauchbar machen.
    /// Für Gruppen, Ordner, Kennwort und Zustand gibt es eigene Wege mit eigener Prüfung.
    /// </summary>
    internal static bool Locked(string name) => Secret(name) || name.StartsWith("msDS-", StringComparison.OrdinalIgnoreCase) || name.StartsWith("msPKI", StringComparison.OrdinalIgnoreCase) || name.StartsWith("ntSecurity", StringComparison.OrdinalIgnoreCase) || Fixed.Contains(name);
    private static readonly HashSet<string> Fixed = new(StringComparer.OrdinalIgnoreCase)
    {
        "accountExpires", "adminCount", "altSecurityIdentities", "cn", "distinguishedName", "dNSHostName", "gPLink", "gPOptions", "groupType", "isCriticalSystemObject", "lockoutTime", "member", "memberOf", "name", "objectCategory", "objectClass", "objectGUID", "objectSid",
        "ou", "primaryGroupID", "pwdLastSet", "sAMAccountName", "sAMAccountType", "servicePrincipalName", "sIDHistory", "systemFlags", "userAccountControl", "userPrincipalName", "userParameters", "userCertificate", "logonHours", "rIDSetReferences", "servicePrincipal", "mS-DS-ConsistencyGuid", "mS-DS-CreatorSID",
    };

    private static readonly HashSet<string> Times = new(StringComparer.OrdinalIgnoreCase) { "accountExpires", "badPasswordTime", "lastLogoff", "lastLogon", "lastLogonTimestamp", "lockoutTime", "pwdLastSet", "msDS-UserPasswordExpiryTimeComputed", "msDS-LastSuccessfulInteractiveLogonTime", "msDS-LastFailedInteractiveLogonTime" };

    public static AdDetailDto Build(Raw raw)
        => new(raw.Id, raw.Dn, AdObjectList.KindOf([raw.Cls]), string.IsNullOrEmpty(raw.Sid) ? null : raw.Sid, raw.IsProtected, null, raw.Created, raw.Changed, [.. (raw.Attributes ?? []).Select(Attribute)],
            raw.Boss is [var id, _] ? id : null, raw.Boss is [_, var name] ? name : null);

    private static AdAttributeDto Attribute(RawAttribute a)
    {
        var values = a.Values ?? [];
        if (Secret(a.Name)) return new(a.Name, [], "secret", Secret: values.Count > 0);
        // Schema von Microsoft: 2.5.5.8 Ja/Nein, 2.5.5.9 Zahl, 2.5.5.16 große Zahl, 2.5.5.10/17/15 binär, 2.5.5.11 Zeit, 2.5.5.1/7/14 Verweis, übrige sind Text.
        var type = a.Syntax switch { "2.5.5.8" => "bool", "2.5.5.9" => "int", "2.5.5.16" => Times.Contains(a.Name) ? "time" : "long", "2.5.5.10" or "2.5.5.15" or "2.5.5.17" => "bytes", "2.5.5.11" => "time", "2.5.5.1" or "2.5.5.7" or "2.5.5.14" => "link", _ => "text" };
        return new(a.Name, [.. values.Select(v => Show(a.Name, v))], type, !a.Fixed && !a.Link && !Locked(a.Name) && type is "text" or "int" or "bool" && !a.Fixed && !a.Link && !Locked(a.Name), Many: !a.Single);
    }

    private static string Show(string name, string value)
    {
        if (value.StartsWith("time:", StringComparison.Ordinal)) return value[5..];
        if (value.StartsWith("bytes:", StringComparison.Ordinal))
        {
            var rest = value[6..];
            if (long.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out var length)) return length > 0 ? $"{length} Bytes" : "Berechtigungen";
            try
            {
                var bytes = Convert.FromBase64String(rest);
                return name.EndsWith("GUID", StringComparison.OrdinalIgnoreCase) && bytes.Length == 16 ? new Guid(bytes).ToString() : Convert.ToHexString(bytes);
            }
            catch (FormatException) { return value; }
        }
        if (Times.Contains(name) && long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
            return AdObjectList.FileTime(value) is > 0 and var s ? DateTimeOffset.FromUnixTimeSeconds(s).UtcDateTime.ToString("o", CultureInfo.InvariantCulture) : "Nie";
        return value;
    }
}
