using Bastion.Server.Data;
using Bastion.Server.Notifications;
using Bastion.Server.Library;

namespace Bastion.Server.Demo;

/// <summary>Regeln, Kanäle und Verlauf der Benachrichtigungen (ab 0.112.0). Verschickt wird in der Demo nichts.</summary>
internal static class DemoNotify
{
    public static async Task CreateAsync(IServiceProvider services, BastionDbContext db, DemoData.World w)
    {
        var notifier = services.GetRequiredService<Notifier>();
        await notifier.SaveAsync(db, new()
        {
            Mail = true, MailHost = "smtp.beispiel.example", MailUser = "bastion@beispiel.example", MailPassword = notifier.Seal("demo"), MailFrom = "bastion@beispiel.example", MailTo = "technik@beispiel.example",
            Graph = true, GraphTenant = "00000000-0000-0000-0000-000000000000", GraphApp = "11111111-1111-1111-1111-111111111111", GraphSecret = notifier.Seal("demo"), GraphUntil = DateOnly.FromDateTime(w.Now.AddMonths(18).DateTime), GraphFrom = "technik@beispiel.example", GraphTo = "technik@beispiel.example",
            Telegram = true, TelegramToken = notifier.Seal("demo"), TelegramChat = "-1001234567890", Webhook = true, WebhookUrl = "https://n8n.beispiel.example/webhook/bastion", Fallback = NotifyChannels.Telegram,
        }, CancellationToken.None);
        await new NotifyTiming { Quiet = true }.SaveAsync(db, CancellationToken.None);

        var first = w.CustomerOf(w.Machine("HL-SRV-01"));
        List<NotifyRuleEntity> rules = [];
        NotifyRuleEntity Rule(string name, string text, NotifyRule rule, bool on = true)
        {
            var at = w.Now.AddDays(-40 + rules.Count);
            NotifyRuleEntity e = new() { Id = DemoData.Id("notify:" + name), Name = name, Description = text, Enabled = on, Order = rules.Count + 1, SettingsJson = rule.Json(), SinceUtc = at, CreatedUtc = at, CreatedBy = "k.probe", UpdatedUtc = at, UpdatedBy = DemoMode.UserName };
            rules.Add(e);
            db.NotifyRules.Add(e);
            return e;
        }
        Rule("Austauschgeräte still", "Stehen ohnehin auf der Liste", new() { Send = false, DeviceTags = ["Austausch geplant"] });
        var servers = Rule("Server und Firewalls", "Bereitschaft, Erinnerung alle 4 Stunden", new() { Classes = [NotifyRule.Server, NotifyRule.Network], Events = [NotifyEvents.Offline, NotifyEvents.Site], Sensors = ["ping", "hardware", "storage", ScriptChecks.SensorId], Scripts = [DemoScripts.Id(DemoScripts.Speicher)], Channel = NotifyChannels.Telegram, Fallback = NotifyChannels.Mail, FallbackTo = "bereitschaft@beispiel.example", Remind = 4, Level = 2 });
        var backups = Rule("Sicherung und Zertifikate", "", new() { Events = [NotifyEvents.Backup, NotifyEvents.VmBackup, NotifyEvents.Certificate], Channel = NotifyChannels.Graph, To = "technik@beispiel.example" });
        var vulns = Rule("Schwachstellen", "Nur kritische", new() { Systems = [NotifyRule.Windows, NotifyRule.Mac, NotifyRule.LinuxServer], Events = [NotifyEvents.Vulnerability], Channel = NotifyChannels.Graph, To = "sicherheit@beispiel.example" });
        var reports = Rule("Problem gemeldet", "Sofort aufs Handy", new() { Events = [NotifyEvents.Report], Channel = NotifyChannels.Telegram, To = "-1001234567890" });
        var customer = Rule($"{first.Name}, Hauptkontakt", "Der Kunde bekommt sie selbst", new() { Customers = [first.Id], Events = [NotifyEvents.Offline], Sensors = ["ups"], Channel = NotifyChannels.Mail, Contact = true });
        Rule("Neue Geräte ins Ticketsystem", "", new() { Events = [NotifyEvents.Device], Channel = NotifyChannels.Webhook, To = "https://n8n.beispiel.example/webhook/neues-geraet" }, on: false);

        NotifyDeliveryEntity Row(NotifyRuleEntity rule, string machine, string kind, string change, short level, string title, string detail, DateTimeOffset at, string state = NotifyDeliveryEntity.Sent, string? to = null)
        {
            var (m, settings) = (w.Machine(machine), NotifyRule.Parse(rule.SettingsJson));
            var (site, owner) = (w.SiteOf(m), w.CustomerOf(m));
            var sent = state == NotifyDeliveryEntity.Sent;
            NotifyDeliveryEntity d = new()
            {
                RuleId = rule.Id, Rule = rule.Name, Event = kind, Kind = change, Incident = $"demo:{db.ChangeTracker.Entries<NotifyDeliveryEntity>().Count()}", Source = $"demo:{machine}:{kind}", Level = level, Channel = settings.Channel, Recipient = to ?? settings.To,
                DeviceId = kind == NotifyEvents.Site ? null : m.Id, SiteId = site.Id, CustomerId = owner.Id, Device = kind == NotifyEvents.Site ? "" : m.Name, Site = site.Name, Customer = owner.Name, Title = title, Detail = detail, AtUtc = at.AddMinutes(-6),
                State = state, CreatedUtc = at.AddMinutes(-1), DueUtc = at, SentUtc = sent ? at : null, Attempts = sent ? 1 : 0, ClosedUtc = at,
            };
            db.NotifyDeliveries.Add(d);
            return d;
        }
        void Write(params NotifyDeliveryEntity[] rows)
        {
            var text = notifier.InDefault(() => NotifyText.Of(new([.. rows], rows.Length > 1), rows[0].Channel, null, "", rows[0].DueUtc));
            var batch = rows.Length > 1 ? Guid.NewGuid() : (Guid?)null;
            foreach (var r in rows) (r.Subject, r.Body, r.BatchId) = (text.Title, text.Message, batch);
        }
        var today = w.Now;
        var site = Row(servers, "HL-SRV-01", NotifyEvents.Site, NotifyDeliveryEntity.Open, 2, "Standort nicht erreichbar", "Alle 6 überwachten Geräte sind seit 11:41 Uhr weg.\nVermutlich Internet oder Strom. Einzelne Geräte meldet Bastion erst wieder, wenn der Standort zurück ist.", today.AddMinutes(-95));
        Write(site);
        var back = Row(servers, "HL-SRV-01", NotifyEvents.Site, NotifyDeliveryEntity.End, 2, "Standort wieder da", "", today.AddMinutes(-72));
        (back.Reference, back.AtUtc) = ("-1001234567890/1", site.AtUtc);
        Write(back);
        var failed = Row(backups, "HAN-SRV-01", NotifyEvents.Backup, NotifyDeliveryEntity.Open, 2, "Sicherung fehlgeschlagen", "Auftrag: Server täglich (Veeam Backup & Replication)\nAuf dem Ziel ist kein Platz mehr.", today.AddHours(-5));
        (failed.Via, failed.Attempts, failed.Error) = (NotifyChannels.Telegram, 2, "Microsoft nimmt gerade nichts mehr an. Bastion versucht es später noch einmal.");
        Write(failed);
        Write(Row(customer, "HL-SRV-01", NotifyEvents.Offline, NotifyDeliveryEntity.Open, 2, "Gerät offline", "", today.AddDays(-2), to: "kontakt@beispiel.example"));
        Write(Row(vulns, "HAN-SRV-01", NotifyEvents.Vulnerability, NotifyDeliveryEntity.Once, 2, "Neue kritische Schwachstelle", "CVE-2026-0001 in Beispielprogramm\nInstalliert: 4.2.0", today.AddDays(-1)));
        Write([.. w.Machines.Where(m => m.Windows).Take(4).Select((m, i) => Row(backups, m.Name, NotifyEvents.Certificate, NotifyDeliveryEntity.Open, 1, $"Zertifikat läuft in {14 + i} Tagen ab", "CN=intern.beispiel.example", today.AddHours(-8)))]);
        var held = Row(backups, "HL-SRV-01", NotifyEvents.Certificate, NotifyDeliveryEntity.Open, 1, "Zertifikat läuft in 21 Tagen ab", "CN=portal.beispiel.example", today.AddMinutes(-20), NotifyDeliveryEntity.Held);
        (held.DueUtc, held.ClosedUtc) = (today.AddHours(9), null);
        Write(Row(reports, "HL-SRV-01", NotifyEvents.Report, NotifyDeliveryEntity.Once, 1, "Benutzer meldet ein Problem", "Der Drucker im Büro druckt nur leere Seiten.", today.AddHours(-3), to: "-1001234567890"));
        var stuck = Row(servers, "HAN-SRV-01", NotifyEvents.Offline, NotifyDeliveryEntity.Open, 2, "Gerät offline", "", today.AddHours(-7), NotifyDeliveryEntity.Failed);
        (stuck.Attempts, stuck.Error) = (6, "Telegram kann an diese Chat-ID nicht senden. Schreib dem Bot zuerst selbst eine Nachricht oder nimm ihn in die Gruppe auf.");
        Write(stuck);
        await db.SaveChangesAsync();
    }
}
