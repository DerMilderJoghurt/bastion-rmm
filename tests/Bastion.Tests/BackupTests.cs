using System.Text.Json;
using Bastion.Agent.Platform.Inventory;
using Bastion.Server.Agents;
using Bastion.Server.Backups;
using Bastion.Server.Languages;
using Bastion.Shared.Contracts;
using SavedJob = Bastion.Server.Backups.BackupJob;

namespace Bastion.Tests;

/// <summary>Eintrag „Backup“ am Gerät und Seite „Backups“ (ab 0.102.0).</summary>
public class BackupTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static long Ms(double hours) => Now.AddHours(hours).ToUnixTimeMilliseconds();
    private static string Json(object value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
    private static object Run(string title, double hours, string tone, string? note = null, string product = BackupAreas.VeeamServer, string? objects = null)
        => new { title, product, tone, note, objects, start = Ms(hours), end = Ms(hours + 0.5), target = "Lager 1" };
    private static SavedJob Only(object job, params object[] runs) => BackupReading.At(Assert.Single(BackupReading.Read(Json(new[] { job }), Json(runs), Now).Jobs), Now.ToUnixTimeMilliseconds());

    // ---- Meldungen in einfachen Worten ----

    [Theory]
    [InlineData("There is not enough space on the disk.", "Am Ziel ist nicht genug Platz.")]
    [InlineData("write failed: No space left on device", "Am Ziel ist nicht genug Platz.")]
    [InlineData("Repository is running low on free space, only 6% free.", "Am Ziel wird der Platz knapp.")]
    [InlineData("job failed with err -5 - Input/output error", "Eine Platte liefert Lesefehler.")]
    [InlineData("VM is locked (backup)", "Das System ist gesperrt.")]
    [InlineData("sync group vm/104 failed - owner check failed (backup@pbs != root@pam)", "Der Besitzer der Sicherungen am Ziel passt nicht.")]
    [InlineData("guest-fsfreeze-freeze failed - got timeout", "Im gesicherten System läuft der Gast-Agent nicht.")]
    [InlineData("Failed to truncate Microsoft SQL Server transaction logs.", "Das Transaktionsprotokoll ließ sich nicht kürzen.")]
    [InlineData("Authentication failed: the credentials for the backup location have expired.", "Die Anmeldung hat nicht geklappt.")]
    [InlineData("job errors: interrupted by signal", "Der Lauf wurde abgebrochen.")]
    public void Messages_in_plain_words(string note, string cause)
    {
        var help = BackupAdvice.For(note, "bad");
        Assert.Equal(cause, help?.Cause);
        Assert.NotEmpty(help!.Steps);
    }

    [Fact]
    public void Messages_name_who_and_where()
    {
        Assert.Equal("Auf dem Ziel „Lager 1“ ist nicht genug Platz.", BackupAdvice.For("No space left on device", "bad", "Lager 1")!.Cause);
        Assert.Equal("SRV-01. Das Transaktionsprotokoll ließ sich nicht kürzen.", BackupAdvice.For("SRV-01, Failed to truncate Microsoft SQL Server transaction logs.", "warn")!.Cause);
        Assert.Equal("1 von 6 fehlgeschlagen: SRV-02. Eine Platte liefert Lesefehler.", BackupAdvice.For("1 von 6 fehlgeschlagen: SRV-02, job failed with err -5 - Input/output error", "bad")!.Cause);
        // Unbekanntes und Erfolgreiches bleibt, wie es ist.
        Assert.Null(BackupAdvice.For("Etwas ganz anderes.", "bad"));
        Assert.Null(BackupAdvice.For("No space left on device", "ok"));
        Assert.Null(BackupAdvice.For(null, "bad"));
        // Beschädigte Sicherungen zählt der Agent schon auf.
        Assert.Null(BackupAdvice.For("2 Sicherungen von vm/103 sind beschädigt.", "bad")!.Cause);
    }

    [Fact]
    public void Advice_is_there_in_english()
    {
        var en = new LanguageStore().Find("en")!;
        var help = new[] { "No space left on device", "running low", "beschädigt", "aborted", "owner check failed", "VM is locked", "VSS writer failed", "truncate transaction logs", "Input/output error", "guest-fsfreeze failed", "license expired", "access denied", "timed out" }
            .Select(n => BackupAdvice.For(n, "bad", "X")).Concat(new[] { BackupAreas.FaultDenied, BackupAreas.FaultShell, BackupAreas.FaultLogin, BackupAreas.FaultOther }.Select(f => BackupAdvice.ForFault(f, "Veeam"))).OfType<BackupHelp>().ToList();
        Assert.True(help.Count > 13, $"{help.Count}");
        Assert.All(help.SelectMany(h => h.Steps.Append(h.Text).Append(h.Cause)).OfType<string>(), t => Assert.NotEqual(t, en.Say(t)));
    }

    /// <summary>„kind“ und Listen lässt die Ausgabe sonst unübersetzt.</summary>
    [Fact]
    public void Answers_speak_the_language_of_the_user()
    {
        var before = Texts.Current;
        try
        {
            var en = new LanguageStore().Find("en")!;
            Texts.Current = new(en, DateStyle.For(null, en));
            Assert.Equal("Then start the backup again.", Assert.Single(BackupAdvice.For("Input/output error", "bad")!.Spoken, s => s.StartsWith("Then", StringComparison.Ordinal)));
            var json = JsonSerializer.Serialize(Only(new { title = "Aufräumen", product = "P", kind = "Gehört zu keinem Job in Proxmox VE" }), Texts.Web);
            Assert.Contains("\"category\":\"Belongs to no job in Proxmox VE\"", json, StringComparison.Ordinal);
            // Namen von Aufträgen bleiben, wie sie sind.
            Assert.Contains("Aufr", json, StringComparison.Ordinal);
        }
        finally { Texts.Current = before; }
    }

    // ---- Zustand ----

    [Fact]
    public void State_follows_the_last_run_and_its_age()
    {
        object Job(string? result, double last, string? plan = null, int running = 0, string? fault = null, string? type = null) => new { title = "A", product = BackupAreas.VeeamServer, result, last = Ms(last), plan, running, fault, type };
        Assert.Equal("ok", Only(Job("ok", -8), Run("A", -8, "ok"), Run("A", -32, "ok")).State);
        Assert.Equal("bad", Only(Job("bad", -8), Run("A", -8, "bad", "x"), Run("A", -32, "ok")).State);
        Assert.Equal("warn", Only(Job("warn", -8), Run("A", -8, "warn", "x")).State);
        Assert.Equal("run", Only(Job("bad", -1, running: 1), Run("A", -32, "ok")).State);
        Assert.Equal("off", Only(Job("bad", -900, plan: "ausgeschaltet")).State);
        Assert.Equal("bad", Only(Job(null, -1, fault: BackupAreas.FaultLogin)).State);
        Assert.Equal("new", Only(new { title = "A", product = "P" }).State);
        // Täglich gelaufen und seit drei Tagen nichts mehr.
        Assert.Equal("old", Only(Job("ok", -73), Run("A", -73, "ok"), Run("A", -97, "ok"), Run("A", -121, "ok")).State);
        // Ein Monatsband ist nach drei Wochen nicht zu alt, nach drei Monaten schon.
        Assert.Equal("ok", Only(Job("ok", -21 * 24), Run("A", -21 * 24, "ok"), Run("A", -51 * 24, "ok"), Run("A", -81 * 24, "ok")).State);
        Assert.Equal("old", Only(Job("ok", -90 * 24), Run("A", -90 * 24, "ok"), Run("A", -120 * 24, "ok")).State);
        // Aufräumen legt keine Sicherung an und wird nie „zu alt“.
        Assert.Equal("ok", Only(Job("ok", -300, type: BackupAreas.Prune), Run("A", -300, "ok"), Run("A", -301, "ok")).State);
        Assert.Equal(["bad", "old", "warn", "ok", "off"], new[] { "ok", "off", "warn", "old", "bad" }.OrderBy(BackupReading.Rank));
    }

    [Fact]
    public void Old_agents_and_broken_data_still_work()
    {
        // Bis 0.101.0 ohne „fault“, „id“ und „modes“.
        var old = Only(new { title = "Alle Aufträge", product = BackupAreas.VeeamServer, state = "Nicht lesbar", note = "Access is denied." });
        Assert.Equal(("bad", BackupAreas.FaultOther), (old.State, old.Fault));
        Assert.Empty(BackupReading.Read(null, null, Now).Jobs);
        Assert.Empty(BackupReading.Read("[]", "[]", Now).Jobs);
        Assert.Equal("Ohne Namen", Only(new { product = "P" }).Title);
    }

    [Fact]
    public void Machines_from_the_runs()
    {
        var state = BackupReading.Read("[]", Json(new[] { Run("A", -8, "ok", objects: "DO-EX-01.firma.example (VM 103)\tok\nDO-DC-01\tok"), Run("A", -40 * 24, "ok", objects: "ALT-01\tok") }), Now);
        Assert.Equal(["do-dc-01", "do-ex-01"], state.Machines.Order());
        Assert.Equal("198.51.100.7", BackupReading.Plain("198.51.100.7"));
    }

    [Fact]
    public void Failed_machines_and_days()
    {
        var job = Only(new { title = "A", product = BackupAreas.VeeamServer, result = "bad", last = Ms(-8), failed = "103\tDO-EX-01\n104" }, Run("A", -8, "bad", "x"), Run("A", -9, "ok"), Run("A", -32, "ok"));
        Assert.Equal([new("103", "DO-EX-01"), new BackupMachine("104", "104")], job.Failed);
        var days = BackupReading.Days([job], Now.ToUnixTimeMilliseconds());
        Assert.Equal(14, days.Count);
        // Am schlechtesten Lauf des Tages hängt die Farbe.
        Assert.Equal(("bad", "ok", null), (days[13]?.Tone, days[12]?.Tone, days[11]?.Tone));
    }

    [Theory]
    [InlineData("13.0.1.2067", "Veeam Backup & Replication 13")]
    [InlineData("12.3.2.4165", "Veeam Backup & Replication 12.3")]
    [InlineData(null, "Veeam Backup & Replication")]
    [InlineData("unbekannt", "Veeam Backup & Replication")]
    public void Program_with_version(string? version, string text) => Assert.Equal(text, BackupReading.Program(BackupAreas.VeeamServer, version));

    // ---- Proxmox VE sichert auf einen Proxmox Backup Server ----

    private static BackupDevice Device(string name, object[] jobs, DateTimeOffset? seen = null, bool online = true)
        => new(Guid.NewGuid(), name, name, "linux", "server", online, seen ?? Now, null, null, null, Now, BackupReading.Read(Json(jobs), "[]", Now));

    [Fact]
    public void Backup_server_shows_the_jobs_that_send_to_it()
    {
        object Guest(string id, string store = "lager") => new { title = id, product = BackupAreas.ProxmoxBackup, type = BackupAreas.Guest, id = $"guest:{store}:{id}", store, guests = id.Split('/')[^1], kind = "Rechner" };
        var pbs = Device("PBS-01", [Guest("vm/103"), Guest("vm/200"), Guest("host/pc-1"), Guest("vm/103", "anderer"), new { title = "Prüfung", product = BackupAreas.ProxmoxBackup, type = BackupAreas.Verify, id = "v1" }]);
        var pve = Device("PVE-01", [new { title = "Alle nachts", product = BackupAreas.ProxmoxVe, store = "198.51.100.20|lager", guests = "103,104", target = "pbs" }, new { title = "Lokal", product = BackupAreas.ProxmoxVe, guests = "103", target = "local" }]);

        var joined = BackupBook.Join(pbs, ["198.51.100.20", "PBS-01"], [pve]).Jobs;
        Assert.Equal(["Alle nachts", "vm/200", "host/pc-1", "vm/103", "Prüfung"], joined.Select(j => j.Title));
        Assert.Equal((pve.Id, "lager"), (joined[0].On!.Id, joined[0].Target));
        // Dieser Gast gehört zu keinem Auftrag, ein fremder Datenspeicher bleibt unberührt.
        Assert.StartsWith("Diesen Gast sichert kein Job", joined[1].Locked, StringComparison.Ordinal);
        Assert.Null(joined[3].Locked);
        // Ein anderer Server bekommt nichts davon.
        Assert.Equal(5, BackupBook.Join(pbs, ["198.51.100.99"], [pve]).Jobs.Count);
        Assert.DoesNotContain(BackupBook.Join(pbs, ["198.51.100.99"], [pve]).Jobs, j => j.On is not null);
    }

    /// <summary>Zwei Proxmox VE sichern je eine VM 100 in zwei Datenspeicher. Beide heißen gleich, gehören aber nicht zusammen.</summary>
    [Fact]
    public void Guests_with_the_same_number_keep_their_own_runs()
    {
        static object Job(string store) => new { title = "VM 100", product = BackupAreas.ProxmoxBackup, type = BackupAreas.Guest, id = $"guest:{store}::vm/100", store, target = store, guests = "100" };
        static object Run(string store, double hours, string tone, bool id = true) => new { title = "VM 100", product = BackupAreas.ProxmoxBackup, tone, start = Ms(hours), end = Ms(hours + 0.1), target = store, id = id ? $"guest:{store}::vm/100" : null };
        var runs = Json(new[] { Run("lager", -60, "bad"), Run("lager", -90, "ok", id: false), Run("zweites", -8, "ok"), Run("zweites", -60, "ok") });
        var jobs = BackupReading.Read(Json(new[] { Job("lager"), Job("zweites") }), runs, Now).Jobs;
        Assert.Equal(["ok", "bad"], jobs[0].Marks.Select(m => m.Tone));
        Assert.Equal(Ms(-89.9), jobs[0].Good);
        Assert.Equal(["ok", "ok"], jobs[1].Marks.Select(m => m.Tone));

        // Der Verlauf behält beide, auch wenn sie zur selben Zeit liefen.
        Assert.Equal(4, AreaRows.Read(AreaRows.KeepRuns(runs, runs, Now)).Count());

        // Nur der Lauf im Datenspeicher des Auftrags gehört zu ihm.
        var pbs = new BackupDevice(Guid.NewGuid(), "PBS-01", "PBS-01", "linux", "server", true, Now, null, null, null, Now, new(jobs, new HashSet<string>()));
        var pve = Device("PVE-01", [new { title = "Alle Gäste", id = "backup-1", product = BackupAreas.ProxmoxVe, store = "PBS-01|zweites", guests = "100", target = "pbs" }]);
        var rows = BackupRuns.Of(runs, BackupBook.Join(pbs, ["PBS-01"], [pve]).Jobs).ToList();
        Assert.Equal([null, null, "Alle Gäste", "Alle Gäste"], rows.Select(r => r.Job));
        Assert.Equal($"{pve.Id}:backup-1", rows[2].Owner);
    }

    [Fact]
    public void Row_shows_the_worst_job()
    {
        var now = Now.ToUnixTimeMilliseconds();
        object Job(string title, string? result, string? plan = null, string? type = null) => new { title, product = BackupAreas.VeeamServer, version = "13.0.1", result, last = Ms(-8), plan, type, note = result == "bad" ? "No space left on device" : null, target = "Lager" };
        var row = BackupBook.Row(Device("S", [Job("Gut", "ok"), Job("Schlecht", "bad"), Job("Aus", "bad", "ausgeschaltet"), Job("Hand", "bad", type: BackupAreas.Manual)]), now, p => p == Server.Users.Permissions.BackupStart);
        Assert.Equal(("bad", "Schlecht", "Auf dem Ziel „Lager“ ist nicht genug Platz."), (row.State, row.Job, row.Why));
        Assert.Equal(["Veeam Backup & Replication 13"], row.Programs);
        Assert.Equal((true, false, false), (row.Start, row.Stop, row.Prune));
        Assert.Equal("ok", BackupBook.Row(Device("S", [Job("Gut", "ok"), Job("Aus", "bad", "ausgeschaltet")]), now, _ => true).State);
        Assert.Equal("off", BackupBook.Row(Device("S", [Job("Aus", "bad", "ausgeschaltet")]), now, _ => true).State);
        var old = new object[] { new { title = "A", product = "P", result = "ok", last = Ms(-200) } };
        Assert.Equal("Gerät seit 4 Tagen offline, seitdem ist keine Sicherung bekannt.", BackupBook.Row(Device("S", old, Now.AddDays(-4), online: false), now, _ => true).Why);
        Assert.Equal("Seit Tagen keine neue Sicherung.", BackupBook.Row(Device("S", old, Now.AddMinutes(-9), online: false), now, _ => true).Why);
    }

    // ---- Agent unter Windows ----

    [Fact]
    public void Cove_sessions()
    {
        const string text = "DSRC\tTYPE\tSTATE\tFLAGS\tSTART\tEND\tSELS\tSELC\tPROCS\tPROCC\tSENTS\tERRC\tREMC\n"
            + "FileSystem\tBackup\tInProcess\t\t2026-06-15 10:00:00\t-\t200\t2\t50\t1\t10\t0\t0\n"
            + "FileSystem\tBackup\tCompletedWithErrors\t\t2026-06-14 10:00:00\t2026-06-14 10:20:00\t200\t2\t200\t2\t30\t2\t0\n"
            + "FileSystem\tRestore\tCompleted\t\t2026-06-14 12:00:00\t2026-06-14 12:20:00\t1\t1\t1\t1\t1\t0\t0\n"
            + "SystemState\tBackup\tCompleted\t\t2026-06-14 10:00:00\t2026-06-14 10:05:00\t9\t1\t9\t1\t9\t0\t0\n"
            + "MsSql\tBackup\tAborted\t\t2026-06-14 10:00:00\t2026-06-14 10:05:00\t9\t1\t9\t1\t9\t0\t0\n";
        var jobs = CoveBackup.Build(text, null, (_, _) => "D:\\a.txt: gesperrt");
        Assert.Equal(["Dateien und Ordner", "Systemstatus", "SQL Server"], jobs.Select(j => j.Name));
        Assert.Equal(2, jobs[0].Runs.Count);
        Assert.Equal((true, 25), (jobs[0].Runs[0].Running, jobs[0].Runs[0].Percent));
        Assert.Equal(("warn", "D:\\a.txt: gesperrt"), (jobs[0].Runs[1].Result, jobs[0].Runs[1].Note));
        Assert.Equal(("ok", "bad"), (jobs[1].Runs[0].Result, jobs[2].Runs[0].Result));
        Assert.Empty(CoveBackup.Build("", null));
        Assert.Null(CoveBackup.ErrorText(""));
        Assert.Contains("a.txt", CoveBackup.ErrorText("2026-06-14 10:00:00\tD:\\a.txt\tgesperrt"));
    }

    [Fact]
    public void Cove_next_run()
    {
        // 15.06.2026 ist ein Montag.
        var now = new DateTime(2026, 6, 15, 12, 0, 0);
        const string head = "ID\tACTV\tNAME\tTIME\tDAYS\tDSRC\tPRESID\tPOSTSID\n";
        Assert.Equal(new DateTime(2026, 6, 16, 3, 0, 0), CoveBackup.Next(head + "1\tyes\tNachts\t03:00\tall\tAll\t0\t0\n", now)?.LocalDateTime);
        Assert.Equal(new DateTime(2026, 6, 17, 3, 0, 0), CoveBackup.Next(head + "1\tyes\tMi\t03:00\tWednesday\tAll\t0\t0\n2\tno\tAus\t13:00\tall\tAll\t0\t0\n", now)?.LocalDateTime);
        Assert.Null(CoveBackup.Next("", now));
    }

    [Fact]
    public void Nakivo_jobs()
    {
        var jobs = NakivoBackup.Build("Job ID | Job name | Current job status | Job last run result\n-------|------|------|------\n1 | Server täglich | idle | successful\n2 | Kopie | running | failed\n3 | Alt | disabled | stopped\n");
        Assert.Equal(["Server täglich", "Kopie", "Alt"], jobs.Select(j => j.Name));
        Assert.Equal(["ok", "bad", "bad"], jobs.Select(j => j.Outcome));
        Assert.Equal((false, true, false), (jobs[0].Busy, jobs[1].Busy, jobs[2].Enabled));
        Assert.Empty(NakivoBackup.Build("Zugriff verweigert"));
        // cli.bat läuft durch cmd.exe.
        Assert.True(NakivoBackup.Safe("Kennwort-1.$#"));
        Assert.All(["", "a\"b", "%PATH%", "a&calc", "a|b", "a>b", "a^b", "a!b", "a\nb", new string('x', 129)], t => Assert.False(NakivoBackup.Safe(t)));
    }

    [Fact]
    public void Acronis_plans()
    {
        const string plans = "Name\tState\tStatus\tLast Start\tUser\tGUID\tNext Start\tEnabled\nHotelserver\tidle\tok\t2026-06-14 22:00:00\tadmin\tAAAA-1\t2026-06-15 22:00:00\ttrue\nAlt\tidle\terror\t\tadmin\tAAAA-2\t\tfalse\n";
        const string acts = "Name\tMachine\tState\tProgress\tStart\tElapsed\tEstimated\tGUID\tResource\tResult\nBackup plan 'Hotelserver'\tH\tcompleted\t100%\t2026-06-14 22:00:00\t00:10:00\t\tB1\t\tfailed\n";
        var jobs = AcronisBackup.Build(plans, acts);
        Assert.Equal((true, false), (jobs[0].Enabled, jobs[1].Enabled));
        var run = Assert.Single(jobs[0].Runs);
        Assert.Equal(("bad", TimeSpan.FromMinutes(10)), (run.Result, run.End - run.Start));
        Assert.Equal("bad", jobs[1].Outcome);
        // Einen Befehl zum Starten beschreibt Acronis nicht.
        Assert.All(jobs, j => Assert.Equal((AcronisBackup.NoStart, ""), (j.Locked, j.Modes)));
        Assert.Empty(AcronisBackup.Build("", ""));
    }

    /// <summary>Welche PowerShell Veeam braucht, steht im Manifest seines Moduls. Die Versionsnummer allein reicht nicht.</summary>
    [Fact]
    public void Veeam_picks_the_right_powershell()
    {
#pragma warning disable CA1416 // reine Textauswertung
        Assert.True(VeeamServer.WantsCore("@{\n PowerShellVersion = '7.4'\n}"));
        Assert.False(VeeamServer.WantsCore("@{\n PowerShellVersion = '5.1'\n}"));
        Assert.True(VeeamServer.WantsCore("@{\n PowerShellVersion = '5.1'\n CompatiblePSEditions = @('Core')\n}"));
        Assert.False(VeeamServer.WantsCore("@{\n CompatiblePSEditions = 'Desktop', 'Core'\n}"));
        Assert.Null(VeeamServer.WantsCore("@{\n # PowerShellVersion = '7.4'\n}"));
        Assert.Equal([null, "pwsh"], VeeamServer.Order(false, "pwsh"));
        Assert.Equal(["pwsh", null], VeeamServer.Order(true, "pwsh"));
        Assert.Equal([null], VeeamServer.Order(false, null));
        Assert.ThrowsAny<Exception>(() => VeeamServer.Order(true, null));
        Assert.True(VeeamServer.WrongShell("The module requires a minimum PowerShell version of '7.0'"));
        Assert.False(VeeamServer.WrongShell("Access is denied."));
#pragma warning restore CA1416
    }
}
