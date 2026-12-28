using Bastion.Server.Data;
using Bastion.Server.OwnPackages.Storage;
using Bastion.Server.Upkeep;

namespace Bastion.Server.Demo;

/// <summary>Beispiele für den Reiter „Wartung“ (ab 0.75.0). Die Demo selbst lässt sich dort weder sichern noch aktualisieren.</summary>
public static class DemoUpkeep
{
    private const string Next = "0.109.0";
    public static DockerView Docker { get; } = new(true, Image: UpdateService.DefaultSource + ":latest");

    public static IReadOnlyList<StoredBackup> Backups(DateTimeOffset now)
    {
        StoredBackup One(double days, long size, string reason, string version)
        {
            var at = now - TimeSpan.FromDays(days);
            return new($"bastion-{TimeZoneInfo.ConvertTime(at, TimeZoneInfo.Local):yyyy-MM-dd-HHmmss}-v{version}{BackupFile.Extension}", size, at, version, reason, null);
        }
        // Heute um 02:00, wenn die Uhr schon so weit ist, sonst gestern.
        var night = (now.ToLocalTime().TimeOfDay > TimeSpan.FromHours(2.1) ? now.ToLocalTime().Date : now.ToLocalTime().Date.AddDays(-1)).AddHours(2);
        StoredBackup Auto(int back, long size) => One((now - new DateTimeOffset(night.AddDays(-back))).TotalDays, size, BackupReasons.Automatic, AppInfo.Version);
        return [Auto(0, 74_812_160), Auto(1, 74_700_928), One(1.4, 74_612_480, BackupReasons.Manual, AppInfo.Version), Auto(2, 74_310_656), One(8.1, 73_190_144, BackupReasons.BeforeUpdate, "0.107.0"), One(31.4, 68_403_200, BackupReasons.Manual, "0.98.0")];
    }

    /// <summary>Zwei Speicherorte, einer davon war gestern nicht erreichbar.</summary>
    public static async Task CreateAsync(BastionDbContext db, BackupPlans plans, DateTimeOffset now, CancellationToken ct = default)
    {
        BackupStoreEntity Store(string name, string kind, StoreSettings settings, long? free, int order) => new()
        {
            Id = Guid.CreateVersion7(), Name = name, Kind = kind, SettingsJson = System.Text.Json.JsonSerializer.Serialize(settings, System.Text.Json.JsonSerializerOptions.Web), TestedUtc = now - TimeSpan.FromHours(3), FreeBytes = free, CreatedUtc = now - TimeSpan.FromDays(40 - order),
        };
        var nas = Store("NAS Büro", StoreKinds.Smb, new(Server: "nas.example.lan", Share: "sicherungen", Folder: "bastion", User: "sicherung"), 1_319_413_953_331, 0);
        var cloud = Store("Cloud", StoreKinds.S3, new("https://s3.example.com", Share: "bastion-backup", User: "bastion", Region: "eu-central-1"), null, 1);
        db.BackupStores.AddRange(nas, cloud);
        var all = Backups(now);
        foreach (var b in all.Where(b => b.Reason is BackupReasons.Automatic or BackupReasons.Manual && b.Version == AppInfo.Version))
            foreach (var s in new[] { nas, cloud })
            {
                var lost = s == cloud && b == all[1];
                db.BackupCopies.Add(new() { StoreId = s.Id, Name = b.Name, Size = b.Size, Reason = b.Reason, Version = b.Version, CreatedUtc = b.CreatedUtc, AtUtc = b.CreatedUtc + TimeSpan.FromMinutes(3), State = lost ? BackupCopyEntity.Failed : BackupCopyEntity.Good, Error = lost ? "Der Server antwortet nicht. Prüfe die Adresse und ob eine Firewall die Verbindung sperrt." : null });
            }
        await db.SaveChangesAsync(ct);
        await plans.SaveAsync(db, new() { Enabled = true, Password = plans.Seal("Demo-Kennwort"), PasswordUtc = now - TimeSpan.FromDays(40), Cleanup = true, AlarmFailed = true, AlarmOld = true, SinceUtc = now, AlarmSinceUtc = now }, ct);
        await plans.NoteAsync(db, _ => new(all[0].CreatedUtc, all[0].CreatedUtc + TimeSpan.FromMinutes(3), all[0].CreatedUtc), ct);
    }

    /// <summary>Die erfundenen Sicherungen mit den Speicherorten aus der Demo-Datenbank.</summary>
    public static async Task<IReadOnlyList<BackupRow>> RowsAsync(BackupStoreService stores, DateTimeOffset now, CancellationToken ct)
    {
        var copies = await stores.CopiesAsync(ct);
        // Die Demo läuft tagelang weiter, die Namen in der Datenbank sind von ihrem Start.
        var saved = copies.OrderByDescending(g => g.First().Copy.CreatedUtc).ToList();
        var known = saved.ConvertAll(g => { var c = g.First().Copy; return new BackupRow(c.Name, c.Size, c.CreatedUtc, c.Version, c.Reason, null, true, [.. g]); });
        return [.. known.Concat(Backups(now).Where(b => b.Reason == BackupReasons.BeforeUpdate || b.Version != AppInfo.Version).Select(b => new BackupRow(b.Name, b.Size, b.CreatedUtc, b.Version, b.Reason, b.Problem, true, []))).OrderByDescending(b => b.CreatedUtc)];
    }

    public static UpdateReport Report(DateTimeOffset now) => new(now - TimeSpan.FromHours(3), Next,
    [
        new("bastion", "Bastion", "Server und Weboberfläche", AppInfo.Version, Next, "update", "", UpdateChecks.Releases),
        new("agent", "Agent", "Freigegebene Version für die Geräte", AppInfo.AgentVersion, AppInfo.AgentVersion, "ok", "", "/settings/agent-version"),
        new("connect", "Bastion Connect", "Programm für SSH, RDP und VPN", "1.20.1", "1.20.1", "ok", "Kommt mit jeder Version von Bastion."),
        new("postgresql", "PostgreSQL", "Datenbank, eigener Container", "18.1", "18.1", "ok", "PostgreSQL 18 bekommt Updates bis 11.2030."),
        new("rustdesk", "RustDesk", "Zweite Fernwartung", "1.4.4", "1.4.4", "ok", "", "/settings/rustdesk"),
        new("vulnerabilities", "CVE", "Schwachstellen-Daten", $"{now:dd.MM.yyyy}", $"{now:dd.MM.yyyy}", "ok", "", "/settings/vulnerabilities"),
        new("geo", "DB-IP, GeoNames", "Standortdaten für die Weltkarte", $"{now:MM.yyyy}", $"{now:MM.yyyy}", "ok", "", "/settings/map"),
    ]);
}
