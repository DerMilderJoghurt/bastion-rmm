using System.Globalization;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Jobs;

namespace Bastion.Server.Demo;

/// <summary>Jobs der Demo (ab 0.100.0) mit den Läufen der letzten vier Wochen, darunter ein paar Fehler. Neue Läufe entstehen danach auf dem normalen Weg.</summary>
internal static class DemoJobs
{
    private const int Weeks = 28;
    /// <summary>Was bei einem Lauf herauskam. Ohne Angaben hat er geklappt.</summary>
    private sealed record Result(string Message, string State = JobRunEntity.Ok, int Seconds = 3, int? Code = null, string Errors = "", string Output = "", string[]? Steps = null, bool Done = false);

    public static async Task CreateAsync(IServiceProvider services, BastionDbContext db, DemoData.World w)
    {
        JobEntity Add(string name, string kind, JobOptions options, string? rule, string[] devices, int age, Action<JobEntity> plan)
        {
            var created = w.Now.AddDays(-age);
            var job = new JobEntity
            {
                Id = DemoData.Id("job:" + name), Name = name, Kind = kind, OptionsJson = JobRules.ToJson(JobRules.Clean(kind, options)), Rules = rule is null ? [] : [DemoData.Id("rule:" + rule)], Devices = [.. devices.Select(d => w.Machine(d).Id)],
                PlanUtc = created, CreatedUtc = created, CreatedBy = "k.probe", UpdatedUtc = created, UpdatedBy = "k.probe", UserId = w.Admin.Id, CatchUp = 3 * JobPlan.Day,
            };
            plan(job);
            db.Jobs.Add(job);
            return job;
        }
        void Weekly(JobEntity j, int time, int days) => (j.Times, j.Repeat, j.Days) = ([time], JobPlan.Weekly, days);
        const int Workdays = 31, Wednesday = 4, Friday = 16, Sunday = 64;

        var restart = Add("Server sonntags neu starten", JobKinds.Power, new() { Op = JobRules.Restart, Users = JobRules.Ask, Warn = 15 }, "Alle Windows-Server", [], 60, j => { Weekly(j, 3 * 60, Sunday); (j.CatchUp, j.Alarm, j.Description) = (0, JobRules.Critical, "Mit den Kunden abgesprochen, sonntags arbeitet dort niemand."); });
        var printer = Add("Druckdienst morgens neu starten", JobKinds.Service, new() { Services = [new("Spooler", "Druckwarteschlange")] }, "Arbeitsplätze Demo Logistik", ["HL-PC-EMPFANG"], 45, j => { Weekly(j, 6 * 60, Workdays); j.RetryMinutes = 15; });
        var policies = Add("Gruppenrichtlinien aktualisieren", JobKinds.Cmd, new() { Script = "gpupdate /force /wait:120", Seconds = 300 }, "Notebooks", [], 20, j => (j.Schedule, j.Every, j.Days, j.FromBoot) = (JobPlan.Every, 480, MaintenanceWindows.EveryDay, true));
        var goodbye = Add("Feierabend: Bitte abmelden", JobKinds.Notice, new() { Title = "Feierabend", Text = "Heute ab 18:00 Uhr werden Updates installiert. Bitte speichert eure Arbeit und meldet euch ab.", Hours = 4 }, null, ["HL-PC-EMPFANG", "HL-PC-BÜRO", "KI-PC-BÜRO"], 40, j => { Weekly(j, 16 * 60, Friday); j.CatchUp = 240; });
        var wake = Add("Arbeitsplätze morgens wecken", JobKinds.Wol, new() { Verify = true }, null, ["HB-PC-01", "HB-PC-02", "HB-PC-LABOR"], 50, j => { Weekly(j, 6 * 60 + 45, Workdays); j.CatchUp = 0; });
        Add("Wartung zum Monatsabschluss", JobKinds.Maintenance, new() { Title = "Monatsabschluss", Minutes = 240 }, null, ["HAN-SRV-01"], 30, j => (j.Times, j.Repeat, j.MonthWeek, j.Days, j.Enabled) = ([18 * 60], JobPlan.Monthly, 5, Friday, false));
        var remove = Add("Alten PDF-Drucker entfernen", JobKinds.Uninstall, new() { Source = JobRules.Windows, Programs = [new("PDF-Drucker Beispiel", "PDF-Drucker Beispiel")] }, "Arbeitsplätze Demo Logistik", [], 7, j => (j.Schedule, j.OnceAt) = (JobPlan.Once, w.Now.AddDays(-6).Date.AddHours(20)));
        var scan = Add("Nachts nach Schwachstellen suchen", JobKinds.Scan, new(), "Alle Windows-Server", [], 25, j => Weekly(j, 60, Wednesday));
        Add("Lager-PCs herunterfahren", JobKinds.Power, new() { Op = JobRules.Shutdown, Users = JobRules.Skip }, null, ["KS-PC-01", "KS-PC-02"], 5, j => (j.Schedule, j.OnceAt, j.CatchUp) = (JobPlan.Once, w.Now.AddDays(-4).Date.AddHours(22), 0));
        // Aus der Bibliothek (ab 0.111.0).
        var clean = Add("Temporäre Dateien am Wochenende aufräumen", JobKinds.Script, new() { ScriptId = DemoScripts.Id("Temporäre Dateien aufräumen") }, "Alle Windows-Server", [], 28, j =>
        {
            Weekly(j, 4 * 60, Sunday);
            j.OptionsJson = JobRules.ToJson(JobRules.Options(j) with { ScriptName = "Temporäre Dateien aufräumen", ScriptOs = ["windows"] });
        });
        // Nur auf einem Gerät: Sie stehen auf der Seite „Jobs“ im Reiter „Einzelne Geräte“.
        var clock = Add("Zeitdienst neu starten", JobKinds.Service, new() { Services = [new("W32Time", "Windows-Zeitgeber")] }, null, ["DO-DC-01"], 30, j => (j.Times, j.Repeat) = ([5 * 60], JobPlan.Daily));
        Add("Neustart nach dem Umbau", JobKinds.Power, new() { Op = JobRules.Restart, Users = JobRules.Warn }, null, ["DO-DC-01"], 2, j => (j.Schedule, j.OnceAt, j.CatchUp, j.Enabled, j.CancelledUtc, j.CancelledBy) = (JobPlan.Once, w.Now.AddDays(3).Date.AddHours(22), 0, false, w.Now.AddDays(-1), "Demo-Admin"));
        await db.SaveChangesAsync();
        var service = services.GetRequiredService<JobService>();
        await service.LoadAsync(db);

        const string Blocked = "Ein Programm hat den Neustart verhindert.", NoSpooler = "Der Dienst „Spooler“ ließ sich nicht starten (Fehler 1068)";
        void Runs(JobEntity job, Func<JobDevice, int, Result?> result)
        {
            foreach (var device in service.Book.Of(job.Id).Keys.Select(id => service.Book.Devices[id]))
            {
                var after = Later(job.PlanUtc, w.Now.AddDays(-Weeks));
                var slots = new List<DateTimeOffset>();
                while (JobPlan.Next(job, device.Zone, after, device.Boot) is { } next && next < w.Now) { slots.Add(next); after = next; }
                // Der Abstand ab Systemstart zählt nur ab dem letzten Start.
                for (var i = 0; i < slots.Count; i++)
                    if (result(device, slots.Count - 1 - i) is { } r) db.JobRuns.Add(Run(w, job, device, slots[i], r));
            }
        }
        // back = 0 ist der letzte Lauf.
        Runs(restart, (d, back) => d.Name == "DO-EX-01" && back == 0
            ? new(Blocked, JobRunEntity.Failed, 915, Steps: ["0 Neustart mit Rückfrage beim Benutzer beauftragt", "4 Niemand ist angemeldet, das Gerät startet neu", "915 Fehlgeschlagen: " + Blocked])
            : new($"Neu gestartet, nach {3 + (d.Name.Length + back) % 5} Minuten wieder da", Seconds: 190 + (d.Name.Length + back) % 5 * 60, Steps: ["0 Neustart mit Rückfrage beim Benutzer beauftragt", "4 Niemand ist angemeldet, das Gerät startet neu"]));
        Runs(printer, (d, back) => d.Name == "HL-PC-EMPFANG" && back is 0 or 1 or 4
            ? new("„Druckwarteschlange“ nicht neu gestartet", JobRunEntity.Failed, 31, 1068, $"Druckwarteschlange: {NoSpooler}\n", Steps: ["1 Dienst „Druckwarteschlange“ nicht neu gestartet: " + NoSpooler, "31 Fehlgeschlagen: „Druckwarteschlange“ nicht neu gestartet"], Done: back == 4)
            : new("„Druckwarteschlange“ neu gestartet", Seconds: 2, Steps: ["2 Dienst „Druckwarteschlange“ neu gestartet"]));
        Runs(policies, (d, back) => back > 20 ? null : new("Fertig nach 11 Sekunden", Seconds: 12, Code: 0, Output: "Die Richtlinie wird aktualisiert...\n\nDie Aktualisierung der Computerrichtlinie wurde erfolgreich abgeschlossen.\nDie Aktualisierung der Benutzerrichtlinie wurde erfolgreich abgeschlossen.\n", Steps: ["0 Befehl an das Gerät geschickt, Höchstdauer 5 Minuten"]));
        Runs(goodbye, (d, back) => d.Name == "KI-PC-BÜRO" && back == 0 ? new("Das Gerät war länger als 4 Stunden nicht erreichbar.", JobRunEntity.Expired) : new("Nachricht angezeigt"));
        Runs(wake, (d, back) => d.Name == "HB-PC-LABOR" && back % 5 == 2 ? new("Das Gerät läuft schon.", JobRunEntity.Skipped, 0) : new($"Nach {2 + back % 2} Minuten wach", Seconds: 130, Steps: ["0 Weckpaket gesendet über HB-SRV-01"]));
        Runs(scan, (d, _) => new("Fertig, 3 Programme mit Schwachstellen", Seconds: 240 + d.Name.Length * 9, Steps: ["0 Scan angefordert"]));
        Runs(remove, (d, _) => d.Name == "DO-PC-03"
            ? new("„PDF-Drucker Beispiel“ nicht deinstalliert", JobRunEntity.Failed, 5, 1602, "PDF-Drucker Beispiel: Für das Programm ist kein stiller Weg bekannt", Steps: ["2 Deinstallation von „PDF-Drucker Beispiel“ nicht möglich: Für das Programm ist kein stiller Weg bekannt"])
            : new("„PDF-Drucker Beispiel“ deinstalliert", Seconds: 34, Steps: ["2 Deinstallation von „PDF-Drucker Beispiel“ beauftragt", "34 „PDF-Drucker Beispiel“ deinstalliert"]));
        Runs(clock, (_, back) => new("„Windows-Zeitgeber“ neu gestartet", Seconds: 2, Steps: ["2 Dienst „Windows-Zeitgeber“ neu gestartet"]));
        Runs(clean, (d, back) => new($"{1.1 + (d.Name.Length + back) % 5 * .6:0.0} GB frei geworden".Replace('.', ','), Seconds: 21 + d.Name.Length, Code: 0, Output: $"{1.1 + (d.Name.Length + back) % 5 * .6:0.0} GB frei geworden".Replace('.', ',')));
        await db.SaveChangesAsync();

        // Zu jedem Fehler, der zuletzt noch offen war, gehört ein Alarm.
        foreach (var g in db.JobRuns.Local.GroupBy(r => (r.JobId, r.AgentId)))
        {
            var last = g.OrderByDescending(r => r.SlotUtc).TakeWhile(r => r.State == JobRunEntity.Failed && r.AckUtc is null).LastOrDefault();
            if (last is null) continue;
            var alarm = new JobAlarmEntity { JobId = g.Key.JobId, AgentId = g.Key.AgentId, Level = service.Book.Jobs[g.Key.JobId].Alarm, StartedUtc = last.FinishedUtc!.Value };
            if (g.Key.JobId == remove.Id) (alarm.HandledUtc, alarm.HandledBy, alarm.HandledNote) = (w.Now.AddDays(-5), "Demo-Admin", "Wird beim nächsten Termin vor Ort entfernt");
            db.JobAlarms.Add(alarm);
        }
        await db.SaveChangesAsync();
    }

    private static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private static JobRunEntity Run(DemoData.World w, JobEntity job, JobDevice device, DateTimeOffset slot, Result r)
    {
        var expired = r.State == JobRunEntity.Expired;
        var start = slot.AddSeconds(1 + device.Name.Length % 4);
        string Line(int seconds, string text) => start.AddSeconds(seconds).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + text;
        var steps = (r.Steps ?? []).Select(s => s.Split(' ', 2)).Select(s => Line(int.Parse(s[0], CultureInfo.InvariantCulture), s[1]));
        var run = new JobRunEntity
        {
            Id = Guid.CreateVersion7(slot), JobId = job.Id, AgentId = device.Id, State = r.State, SlotUtc = slot, DueUtc = slot, UntilUtc = slot.AddMinutes(Math.Max(10, job.CatchUp)), CreatedUtc = slot, StartedUtc = expired ? null : start,
            FinishedUtc = expired ? slot.AddMinutes(job.CatchUp) : start.AddSeconds(r.Seconds), Message = r.Message, Code = r.Code, Errors = r.Errors, Output = r.Output,
            Log = expired ? "" : string.Join('\n', steps.Prepend(Line(0, $"Der Job beginnt ({JobRules.KindText(job)})"))),
        };
        if (r.Done) (run.AckUtc, run.AckBy, run.AckNote) = (run.FinishedUtc!.Value.AddHours(3), "Demo-Admin", "Treiber war gerade in Arbeit");
        return run;
    }
}
