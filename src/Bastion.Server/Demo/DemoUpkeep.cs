using Bastion.Server.Upkeep;

namespace Bastion.Server.Demo;

/// <summary>Beispiele für den Reiter „Wartung“ (ab 0.75.0). Die Demo selbst lässt sich dort weder sichern noch aktualisieren.</summary>
public static class DemoUpkeep
{
    private const string Next = "0.99.0";
    public static DockerView Docker { get; } = new(true, Image: UpdateService.DefaultSource + ":latest");

    public static IReadOnlyList<StoredBackup> Backups(DateTimeOffset now)
    {
        StoredBackup One(double days, long size, string reason, string version)
        {
            var at = now - TimeSpan.FromDays(days);
            return new($"bastion-{TimeZoneInfo.ConvertTime(at, TimeZoneInfo.Local):yyyy-MM-dd-HHmmss}-v{version}{BackupFile.Extension}", size, at, version, reason, null);
        }
        return [One(1.2, 74_612_480, BackupReasons.Manual, AppInfo.Version), One(8.1, 73_190_144, BackupReasons.BeforeUpdate, "0.74.0"), One(31.4, 68_403_200, BackupReasons.Manual, "0.74.0")];
    }

    public static UpdateReport Report(DateTimeOffset now) => new(now - TimeSpan.FromHours(3), Next,
    [
        new("bastion", "Bastion", "Server und Weboberfläche", AppInfo.Version, Next, "update", "", UpdateChecks.Releases),
        new("agent", "Agent", "Freigegebene Version für die Geräte", AppInfo.AgentVersion, AppInfo.AgentVersion, "ok", "", "/settings/agent-version"),
        new("connect", "Bastion Connect", "Programm für SSH, RDP und VPN", "1.17.2", "1.17.2", "ok", "Kommt mit jeder Version von Bastion."),
        new("postgresql", "PostgreSQL", "Datenbank, eigener Container", "18.1", "18.1", "ok", "PostgreSQL 18 bekommt Updates bis 11.2030."),
        new("rustdesk", "RustDesk", "Zweite Fernwartung", "1.4.4", "1.4.4", "ok", "", "/settings/rustdesk"),
        new("vulnerabilities", "CVE", "Schwachstellen-Daten", $"{now:dd.MM.yyyy}", $"{now:dd.MM.yyyy}", "ok", "", "/settings/data#schwachstellen"),
        new("geo", "DB-IP, GeoNames", "Standortdaten für die Weltkarte", $"{now:MM.yyyy}", $"{now:MM.yyyy}", "ok", "", "/settings/map"),
    ]);
}
