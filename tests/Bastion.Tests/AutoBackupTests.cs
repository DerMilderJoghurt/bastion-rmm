using Bastion.Server.Data;
using Bastion.Server.OwnPackages;
using Bastion.Server.OwnPackages.Storage;
using Bastion.Server.Patching;
using Bastion.Server.Upkeep;
using Bastion.Server.Users;
using Microsoft.AspNetCore.DataProtection;

namespace Bastion.Tests;

/// <summary>Automatische Sicherung von Bastion selbst und ihre Speicherorte (ab 0.108.0).</summary>
public sealed class AutoBackupTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    private static DateTimeOffset At(int day, int hour, int minute = 0) => new DateTimeOffset(2026, 6, day, hour, minute, 0, TimeSpan.FromHours(2)).ToUniversalTime();
    private static readonly BackupPlan On = new() { Enabled = true, Password = "verschlüsselt", SinceUtc = At(1, 0) };

    [Fact]
    public void Ab_Werk_ist_alles_aus()
    {
        var plan = new BackupPlan();
        Assert.False(plan.Enabled || plan.Cleanup || plan.AlarmFailed || plan.AlarmOld);
        Assert.Null(plan.Problem());
        Assert.Null(AutoBackup.Due(plan with { SinceUtc = At(1, 0) }, new(), Berlin, At(2, 2), At(1, 0)));
        Assert.False(AutoBackup.TooOld(plan, new(), At(30, 0)));
    }

    [Fact]
    public void Der_Zeitplan_wird_geprueft()
    {
        Assert.Null(On.Problem());
        Assert.Contains("Kennwort", (On with { Password = null }).Problem());
        Assert.NotNull((On with { Schedule = "irgendwas" }).Problem());
        Assert.NotNull((On with { Times = [] }).Problem());
        Assert.NotNull((On with { Times = [1440] }).Problem());
        Assert.NotNull((On with { Days = 0 }).Problem());
        Assert.NotNull((On with { Schedule = Timetable.Every, Every = 0 }).Problem());
        Assert.NotNull((On with { Keep = 0 }).Problem());
        Assert.NotNull((On with { OldDays = BackupPlan.MaxOldDays + 1 }).Problem());
    }

    /// <summary>Wer nur montags sichert, bekäme bei „Zu alt ab 2 Tagen“ jeden Mittwoch einen falschen Alarm.</summary>
    [Fact]
    public void Der_Alarm_passt_zum_Zeitplan()
    {
        var monday = On with { Days = 1, AlarmOld = true };
        Assert.Equal(7, monday.MaxGapDays);
        Assert.Contains("7 Tage", monday.Problem());
        Assert.Null((monday with { OldDays = 7 }).Problem());
        Assert.Equal(1, On.MaxGapDays);
        Assert.Equal(3, (On with { Days = 0b0011111 }).MaxGapDays);
        Assert.Equal(4, (On with { Days = 0b0001001 }).MaxGapDays);
        Assert.Equal(1, (On with { Schedule = Timetable.Every, Every = 360 }).MaxGapDays);
        Assert.Equal(3, (On with { Schedule = Timetable.Every, Every = 3 * 1440 }).MaxGapDays);
    }

    [Fact]
    public void Jeder_Termin_laeuft_einmal_und_nichts_wird_vor_der_Einrichtung_nachgeholt()
    {
        var start = At(1, 0);
        Assert.Equal(At(2, 2), AutoBackup.Due(On, new(At(1, 2)), Berlin, At(2, 2, 1), start));
        Assert.Null(AutoBackup.Due(On, new(At(2, 2)), Berlin, At(2, 2, 1), start));
        // War Bastion um 2 Uhr aus, läuft die Sicherung nach dem Start.
        Assert.Equal(At(2, 2), AutoBackup.Due(On, new(At(1, 2)), Berlin, At(2, 8), At(2, 7)));
        // Um 8 Uhr eingeschaltet: Der Termin von 2 Uhr zählt nicht mehr.
        Assert.Null(AutoBackup.Due(On with { SinceUtc = At(2, 8) }, new(), Berlin, At(2, 8, 1), start));
        Assert.Equal(At(3, 2), AutoBackup.Due(On with { SinceUtc = At(2, 8) }, new(), Berlin, At(3, 2, 1), start));
    }

    [Fact]
    public void Eine_zu_alte_Sicherung_meldet_Bastion_einmal_am_Tag()
    {
        var plan = On with { AlarmOld = true, OldDays = 2, AlarmSinceUtc = At(10, 0) };
        // Ohne eine einzige gute zählt die Zeit ab dem Einschalten.
        Assert.False(AutoBackup.TooOld(plan, new(), At(11, 0)));
        Assert.True(AutoBackup.TooOld(plan, new(), At(12, 1)));
        Assert.False(AutoBackup.TooOld(plan, new(GoodUtc: At(11, 2)), At(13, 1)));
        Assert.True(AutoBackup.TooOld(plan, new(GoodUtc: At(11, 2)), At(13, 3)));
        Assert.False(AutoBackup.TooOld(plan, new(GoodUtc: At(11, 2), ToldUtc: At(13, 3)), At(14, 2)));
        Assert.True(AutoBackup.TooOld(plan, new(GoodUtc: At(11, 2), ToldUtc: At(13, 3)), At(14, 3)));
        Assert.False(AutoBackup.TooOld(plan with { AlarmOld = false }, new(GoodUtc: At(1, 2)), At(13, 3)));
    }

    [Fact]
    public void Aufraeumen_trifft_nur_automatische_Sicherungen()
    {
        (string Name, string Reason, DateTimeOffset At)[] all =
        [
            ("neu", BackupReasons.Automatic, At(5, 2)), ("alt", BackupReasons.Automatic, At(3, 2)), ("mittel", BackupReasons.Automatic, At(4, 2)),
            ("hand", BackupReasons.Manual, At(1, 2)), ("vorher", BackupReasons.BeforeRestore, At(1, 3)),
        ];
        string[] Gone(int keep) => [.. BackupCopies.Surplus(all, b => b.Reason, b => b.At, keep).Select(b => b.Name)];
        Assert.Equal(["alt"], Gone(2));
        Assert.Equal(["mittel", "alt"], Gone(1));
        Assert.Empty(Gone(3));
        // Die letzte bleibt immer.
        Assert.Equal(["mittel", "alt"], Gone(0));
    }

    [Fact]
    public void Der_Dateiname_nennt_Zeit_Version_und_Anlass()
    {
        var at = new DateTimeOffset(2026, 6, 15, 12, 30, 5, TimeSpan.Zero);
        var local = TimeZoneInfo.ConvertTime(at, TimeZoneInfo.Local).DateTime;
        foreach (var reason in new[] { BackupReasons.Automatic, BackupReasons.Manual })
            Assert.Equal(new BackupNames.Parts(local, "0.108.0", reason), BackupNames.Read(BackupNames.Of(at, "0.108.0", reason)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("urlaub.bastion-backup")]
    [InlineData("bastion-2026-13-01-020000-v0.108.0.bastion-backup")]
    [InlineData("../bastion-2026-06-15-020000-v0.108.0.bastion-backup")]
    [InlineData("bastion-2026-06-15-020000-v0.108.0/x.bastion-backup")]
    [InlineData("bastion-2026-06-15-020000-v0.108.0.bastion-backup\n")]
    [InlineData("bastion-2026-06-15-020000-v0.108.0.bastion-backup.teil")]
    public void Fremde_Dateien_fasst_Bastion_nicht_an(string? name) => Assert.Null(BackupNames.Read(name));

    [Fact]
    public void Das_Kennwort_liegt_nie_offen_da()
    {
        var plans = new BackupPlans(new EphemeralDataProtectionProvider());
        var sealed_ = plans.Seal("ein langes Kennwort");
        Assert.DoesNotContain("Kennwort", sealed_);
        Assert.Null(plans.Open());
        Assert.NotNull(BackupStoreService.Problem("ein langes Kennwort", "ein anderes Kennwort"));
        Assert.NotNull(BackupStoreService.Problem("kurz", "kurz"));
        Assert.NotNull(BackupStoreService.Problem(null, null));
        Assert.NotNull(BackupStoreService.Problem(new('a', 201), new('a', 201)));
        Assert.Null(BackupStoreService.Problem("ein langes Kennwort", "ein langes Kennwort"));
    }

    [Fact]
    public void Sicherungen_haben_ihren_eigenen_lokalen_Ordner()
    {
        Assert.Equal(BackupCopies.LocalFolder, OwnStoreService.Clean(StoreKinds.Local, new(), "/data", BackupCopies.LocalFolder).Settings.Folder);
        Assert.NotEqual(BackupCopies.LocalFolder, OwnStoreService.Clean(StoreKinds.Local, new(), "/data").Settings.Folder);
    }

    [Fact]
    public async Task Ein_Speicherort_der_nicht_antwortet_haelt_nichts_auf()
    {
        using var stop = new CancellationTokenSource();
        // Abbrechen von außen ist kein Fehler des Speicherorts.
        var work = BackupCopies.GuardAsync((ct, _) => Task.Delay(Timeout.Infinite, ct), stop.Token);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work);
        await Assert.ThrowsAsync<StoreException>(() => BackupCopies.GuardAsync((_, _) => throw new OperationCanceledException(), default));
    }

    // ---- Was liegt am Speicherort? ----

    [Fact]
    public async Task Ein_Ordner_zaehlt_seine_Sicherungen_auf()
    {
        var folder = Directory.CreateTempSubdirectory("bastion-sicherungen-");
        try
        {
            using FolderStorage store = new(new(Folder: "/gibt/es/nicht"), folder.FullName);
            Assert.Empty(await store.ListAsync(BackupFile.Extension, default));
            await store.PutAsync("a.bastion-backup", new MemoryStream([1, 2, 3]), 3, default);
            await store.PutAsync("notiz.txt", new MemoryStream([1]), 1, default);
            Directory.CreateDirectory(Path.Combine(folder.FullName, "ordner.bastion-backup"));
            Assert.Equal([new StoredFile("a.bastion-backup", 3)], await store.ListAsync(BackupFile.Extension, default));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void Neue_Rechte_hat_nach_dem_Update_nur_der_Vollzugriff()
    {
        foreach (var key in new[] { Permissions.SystemMaintainAutomatic, Permissions.VpnOwnChoose })
            Assert.Empty(PermissionCatalog.All.Single(p => p.Key == key).Old);
    }
}
