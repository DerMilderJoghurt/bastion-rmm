using System.Text.Json;
using Bastion.Server.Community;
using Bastion.Server.Data;
using Bastion.Server.Workflows;
using C = Bastion.Server.Workflows.WorkflowCatalog;

namespace Bastion.Server.Demo;

/// <summary>Workflows der Demo (ab 0.111.0) aus den mitgelieferten Vorlagen, mit Läufen der letzten Wochen, einem Knopf im Agent-Fenster und einer offenen Freigabe.</summary>
internal static class DemoWorkflows
{
    public static async Task CreateAsync(BastionDbContext db, DemoData.World w)
    {
        var templates = WorkflowTemplates.List().ToDictionary(t => t.Key);
        List<(WorkflowEntity Entity, WorkflowDefinition Plan)> made = [];
        WorkflowEntity Add(string key, int age, bool on, Action<WorkflowDefinition>? change = null)
        {
            var (t, at) = (templates[key], w.Now.AddDays(-age));
            var d = t.Definition;
            change?.Invoke(d);
            foreach (var s in d.Steps.Where(s => C.StepOf(s.Kind)?.Disturbs == true)) s.Confirmed = true;
            WorkflowEntity e = new()
            {
                Id = DemoData.Id("workflow:" + key), Key = DemoData.Id("workflow-key:" + key), Name = t.Name, Description = t.Text, Enabled = on, Tags = [.. t.Tags], DefinitionJson = d.Json(), Minutes = t.Minutes,
                OwnerId = w.Admin.Id, CreatedUtc = at, CreatedBy = "k.probe", UpdatedUtc = at, UpdatedBy = DemoMode.UserName,
            };
            db.Workflows.Add(e);
            made.Add((e, d));
            return e;
        }
        static WorkflowStep Step(WorkflowDefinition d, string kind) => d.Steps.First(s => s.Kind == kind);

        var fresh = Add("new-pc", 40, true, d => Step(d, "job").With["job"] = DemoData.Id("job:Gruppenrichtlinien aktualisieren").ToString());
        var domain = Add("dc", 40, true);
        var disk = Add("disk", 33, true, d => Step(d, C.Script).With["script"] = DemoScripts.Id("Temporäre Dateien aufräumen").ToString());
        var offline = Add("offline", 33, true);
        var admin = Add("admin", 21, true);
        var printer = Add("printer", 14, true);
        var retire = Add("retire", 14, true);
        Add("unseen", 3, false);
        db.Templates.AddRange(new (string Name, string Title, string Text)[]
        {
            ("Wartung am Abend", "Wartung heute Abend", "Heute ab 18:00 Uhr installieren wir Updates. Bitte speichert eure Arbeit und lasst den PC eingeschaltet."),
            ("Neustart nötig", "Bitte neu starten", "Dein PC braucht einen Neustart, damit die letzten Updates fertig werden. Bitte starte ihn heute noch neu."),
        }.Select(t => new TemplateEntity { Id = DemoData.Id("message:" + t.Name), Kind = MessageTexts.Kind, Name = t.Name, Json = new MessageText(t.Title, t.Text).Json(), UpdatedUtc = w.Now.AddDays(-9), UpdatedBy = "k.probe" }));
        await db.SaveChangesAsync();

        var words = await WorkflowWords.LoadAsync(db, CancellationToken.None);
        // Läuft einen Plan so ab, wie es der Server täte: Zeile für Zeile, bis „fail“ oder „wait“ ihn anhält.
        WorkflowRunEntity Run(WorkflowEntity e, string device, double days, string trigger, string reason, bool then = true, int fail = 0, string message = "", int wait = 0, WorkflowPending? pending = null)
        {
            var (m, start) = (w.Machine(device), w.Now.AddDays(-days));
            var d = made.First(x => x.Entity == e).Plan;
            var plan = WorkflowPlan.Of(then ? d.Then : d.Else, _ => null);
            List<WorkflowLog> log = [];
            var at = start;
            foreach (var (item, n) in plan.Where(p => p.Step is not null).Select((p, i) => (p, i + 1)))
            {
                var (title, more) = words.Step(item.Step!);
                more = more.Replace("{Gerät}", m.Name).Replace("{Kunde}", w.CustomerOf(m).Name).Replace("{Datum}", start.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture)).Replace("{Eingabe.grund}", "Ersetzt").Replace("{Meldung}", "Laufwerk C: nur noch 4 % frei").Replace("{Name}", "k.probe");
                log.Add(new(item.Number, item.Step!.Kind, title, more, n == fail ? "failed" : n == wait ? "wait" : "ok", n == fail || n == wait ? message : "", at, 400 + n * 370));
                at = at.AddSeconds(item.Step.Kind == C.Wait ? 900 : item.Step.Kind == "job" ? 95 : 2);
                if (n == fail || n == wait) break;
            }
            WorkflowRunEntity r = new()
            {
                Id = DemoData.Id($"workflow-run:{e.Name}:{device}:{days}"), WorkflowId = e.Id, Name = e.Name, Number = 1, DeviceId = m.Id, Device = m.Name, Place = $"{w.CustomerOf(m).Name}, {w.SiteOf(m).Name}", CustomerId = w.CustomerOf(m).Id,
                Trigger = trigger, Reason = reason, OwnerId = w.Admin.Id, Branch = then ? "then" : "else", PlanJson = JsonSerializer.Serialize(plan, WorkflowDefinition.Options), LogJson = JsonSerializer.Serialize(log, WorkflowDefinition.Options),
                DataJson = new WorkflowData { Wait = pending }.Json(), BatchId = DemoData.Id($"workflow-batch:{e.Name}:{days}"), StartedUtc = start,
            };
            if (wait > 0) (r.State, r.WakeUtc, r.Position) = (WorkflowRunEntity.Approval, pending!.Until, wait - 1);
            else (r.State, r.FinishedUtc, r.Minutes, r.Message, r.Position) = (fail > 0 ? WorkflowRunEntity.Failed : WorkflowRunEntity.Ok, at, fail > 0 ? 0 : e.Minutes, fail > 0 ? message : "", plan.Count);
            db.WorkflowRuns.Add(r);
            return r;
        }

        foreach (var (name, days) in new[] { ("HAN-PC-03", 27.3), ("DO-PC-03", 18.2), ("HB-PC-02", 6.4) }) Run(fresh, name, days, C.New, "Neues Gerät");
        Run(fresh, "DO-NB-01", 11.1, C.New, "Neues Gerät", fail: 2, message: "Das Gerät war nicht erreichbar.");
        foreach (var (name, days) in new[] { ("HAN-DC-01", 39.0), ("DO-DC-01", 39.0) }) Run(domain, name, days, C.Role, "Active Directory-Domänendienste: neu");
        foreach (var (name, days) in new[] { ("HL-SRV-01", 24.6), ("HAN-PC-HALLE", 15.8), ("HL-SRV-01", 8.3), ("HAN-BACKUP", 2.7) }) Run(disk, name, days, C.Alarm, "Alarm: Freier Speicher (Kritisch)");
        foreach (var (name, days) in new[] { ("KS-SRV-01", 20.5), ("DO-ARCHIV-01", 12.9), ("KS-SRV-01", 0.12) }) Run(offline, name, days, C.Offline, "Seit 10 Minuten offline");
        Run(admin, "HAN-NB-01", 4.4, C.Admin, "Neuer Administrator: k.probe");
        foreach (var (name, days) in new[] { ("HL-PC-EMPFANG", 13.2), ("HAN-PC-02", 9.6), ("HL-PC-EMPFANG", 5.1), ("DO-PC-02", 1.3) }) Run(printer, name, days, C.Button, "Der Benutzer hat auf „Drucker reparieren“ geklickt");
        // Entfernt wird erst, wenn jemand zustimmt.
        const string Ask = "Darf Bastion „HAN-PC-HALLE“ jetzt entfernen?";
        var open = Run(retire, "HAN-PC-HALLE", 0.05, C.Hand, "Von Hand gestartet", wait: 2, message: Ask, pending: new("approval", null, w.Now.AddDays(6), Text: Ask));
        open.By = "k.probe";
        db.WorkflowNotices.AddRange(
            new WorkflowNoticeEntity { Id = DemoData.Id("workflow-notice:1"), UserId = w.Admin.Id, Title = "Freigabe nötig", Text = Ask, Link = $"/workflows?run={open.Id}", AtUtc = open.StartedUtc },
            new WorkflowNoticeEntity { Id = DemoData.Id("workflow-notice:2"), UserId = w.Admin.Id, Title = "Server offline", Text = "KS-SRV-01 ist seit mehr als 10 Minuten weg.", Link = "/workflows?tab=runs", AtUtc = w.Now.AddHours(-3), ReadUtc = w.Now.AddHours(-2) });
        await db.SaveChangesAsync();
    }
}
