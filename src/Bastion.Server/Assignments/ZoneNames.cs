namespace Bastion.Server.Assignments;

/// <summary>Zeitzone eines Geräts als Name wie „Europe/Berlin“ (ab 0.82.2). Windows und ältere Agents melden sie anders.</summary>
public static class ZoneNames
{
    private static readonly HashSet<string> Utc = new(StringComparer.OrdinalIgnoreCase) { "UTC", "Etc/UTC", "Etc/UCT", "Etc/Universal", "Etc/Zulu", "UCT", "Universal", "Zulu", "Coordinated Universal Time" };

    /// <summary>„W. Europe Standard Time (UTC+01:00)“ wird „Europe/Berlin“. Was keiner Zone sicher zuzuordnen ist, etwa „CET“, bleibt, wie das Gerät es meldet.</summary>
    public static string? Of(string? reported)
    {
        var name = reported?.Split(" (UTC")[0].Trim();
        if (string.IsNullOrEmpty(name)) return null;
        if (!Utc.Contains(name) && !name.Contains('/') && TimeZoneInfo.TryConvertWindowsIdToIanaId(name, out var iana)) name = iana;
        return Utc.Contains(name) ? "UTC" : name;
    }

    /// <summary>Name der Zone unter Windows, null = dort gibt es sie nicht. Der Agent kann selbst nicht umrechnen, ihm fehlen die Tabellen dafür.</summary>
    public static string? Windows(string iana) => TimeZoneInfo.TryConvertIanaIdToWindowsId(iana, out var id) ? id : null;
}
