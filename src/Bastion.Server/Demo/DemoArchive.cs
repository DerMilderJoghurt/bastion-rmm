using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Jobs;
using Bastion.Server.Checks;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Demo;

/// <summary>Alte Geräte, das Archiv und Lösungen zu Alarmen für die Demo (ab 0.114.0).</summary>
internal static class DemoArchive
{
    private static SoftwareDto Program(string name, string version, string publisher) => new(name, name, version, publisher, null, "registry", "machine", null, null, null, true);

    public static async Task CreateAsync(BastionDbContext db, DemoData.World w)
    {
        (string Name, string Like, string Maker, string Model, string Serial, string User, int Days, string? Note, string Notes, string[] Tags)[] old =
        [
            ("HL-PC-ALT-02", "HL-SRV-01", "Dell Inc.", "OptiPlex 3050", "DEMO7Q2L", "m.beispiel", 214, null, "Steht im Lager, Festplatte ausgebaut.", ["Büro"]),
            ("DO-NB-ALT-05", "DO-DC-01", "LENOVO", "ThinkPad L480", "DEMOPF1X", "t.muster", 97, null, "", ["Außendienst"]),
            ("HAN-PC-ALT-01", "HAN-SRV-01", "HP", "ProDesk 400 G4", "DEMOCZC8", "a.probe", 320, "Ersetzt durch HAN-PC-01", "Alte Buchhaltung, Lizenz ist umgezogen.", ["Büro", "Buchhaltung"]),
        ];
        foreach (var o in old)
        {
            var like = w.Machine(o.Like);
            var seen = w.Now.AddDays(-o.Days);
            db.Agents.Add(new()
            {
                Id = DemoData.Id("old:" + o.Name), SiteId = w.Sites[like.Site].Id, Hostname = o.Name, OsPlatform = "windows", OsDescription = "Microsoft Windows 10 Pro", AgentVersion = "0.80.1", DeviceType = "PC",
                SecretHash = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32), Manufacturer = o.Maker, Model = o.Model, SerialNumber = o.Serial, LastUser = o.User, Notes = o.Notes, Tags = [.. o.Tags],
                CreatedUtc = w.Now.AddDays(-900), LastSeenUtc = seen, LastInventoryUtc = seen, LastUserSeenUtc = seen, SoftwareUtc = seen,
                SoftwareJson = JsonSerializer.Serialize(new[] { Program("7-Zip 24.08 (x64)", "24.08", "Igor Pavlov"), Program("IrfanView 4.67 (64-bit)", "4.67", "Irfan Skiljan"), Program("Audacity 3.6.4", "3.6.4", "Audacity Team"), Program("Beispiel ERP Client", "11.2", "Beispiel Software GmbH") }, JsonSerializerOptions.Web),
                ArchivedUtc = o.Note is null ? null : w.Now.AddDays(-30), ArchivedBy = o.Note is null ? null : w.Staff[0].Username, ArchivedNote = o.Note,
            });
            UpdateStateDto updates = new(seen, "Windows Update", [], [], null, 0, null, null, false, true,
                [new("7-Zip 24.08 (x64)", "7zip.7zip", "24.08", null, "winget"), new("IrfanView 4.67 (64-bit)", "IrfanSkiljan.IrfanView", "4.67", null, "winget"), new("Audacity 3.6.4", "Audacity.Audacity", "3.6.4", null, "winget")], ["winget"]);
            db.AgentSnapshots.Add(new() { AgentId = DemoData.Id("old:" + o.Name), Kind = AgentActions.Updates, AtUtc = seen, DataJson = JsonSerializer.Serialize(updates, JsonSerializerOptions.Web) });
        }

        // Was beim letzten gleichen Alarm geholfen hat.
        void Solve(CheckEntity? check, JobEntity? job, string sensor, string name, Guid device, string text, int days)
        {
            if (w.Machines.FirstOrDefault(m => m.Id == device) is not { } m) return;
            db.AlarmSolutions.Add(new()
            {
                Id = Guid.CreateVersion7(), CheckId = check?.Id, JobId = job?.Id, Sensor = sensor, Name = name, DeviceId = device, Device = m.Name, CustomerId = w.CustomerOf(m).Id, Text = text, By = w.Staff[0].DisplayName,
                AtUtc = w.Now.AddDays(-days), AlarmUtc = w.Now.AddDays(-days).AddHours(-2),
            });
        }
        var alarms = await db.CheckAlarms.AsNoTracking().Where(a => a.EndedUtc == null && a.CheckId != null).OrderBy(a => a.StartedUtc).Take(4).ToListAsync();
        var ids = alarms.ConvertAll(a => a.CheckId!.Value);
        var checks = await db.Checks.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id);
        static string Helped(string sensor) => sensor switch
        {
            "condition" => "Alte Protokolle und den Ordner für temporäre Dateien geleert, danach war wieder genug Platz.",
            "line" => "Stecker am Router lose. Festgesteckt, danach war die Leitung wieder da.",
            "hardware" => "Beim Hersteller gemeldet und das Teil im laufenden Betrieb getauscht.",
            _ => "Dienst neu gestartet. Beim zweiten Mal half erst ein Neustart des Geräts.",
        };
        foreach (var (a, i) in alarms.Select((a, i) => (a, i)))
            if (checks.GetValueOrDefault(a.CheckId!.Value) is { } c) Solve(c, null, c.Sensor, c.Name, a.DeviceId, Helped(c.Sensor), 9 + i * 13);
        if (await db.JobAlarms.AsNoTracking().Where(a => a.EndedUtc == null).OrderBy(a => a.StartedUtc).FirstOrDefaultAsync() is { } failed && await db.Jobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == failed.JobId) is { } job)
            Solve(null, job, AlarmSolutions.Job, job.Name, failed.AgentId, "Das Kennwort des Dienstkontos war abgelaufen. Neu gesetzt, danach lief der Job wieder.", 21);
        await db.SaveChangesAsync();
    }
}
