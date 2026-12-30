using System.Text.Json;
using Bastion.Server.Checks;
using Bastion.Server.Checks.Server;
using Bastion.Server.Data;
using Bastion.Server.Microsoft365;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Demo;

/// <summary>Erfundene Microsoft 365 (ab 0.115.0): bei der Demo Logistik zwei, in der Zentrale mit allen Lizenzen. In der Kanzlei fehlt Entra ID P1, dort zeigt Bastion, was deshalb nicht geht.</summary>
internal static class DemoM365
{
    private const long Mb = 1L << 20, Gb = 1L << 30, Tb = 1L << 40;
    private sealed record Plan(string Key, string Customer, string Name, string Domain, int People, int First, bool Rich, bool Calm, string Machines);
    private static readonly Plan[] Plans =
    [
        new("logistik", "Demo Logistik AG", "Zentrale", "logistik.example", 46, 0, true, false, "DO-"),
        new("sued", "Demo Logistik AG", "Süddeutschland", "logistik-sued.example", 12, 60, true, true, "M-"),
        new("kanzlei", "Kanzlei Beispiel & Partner", "Kanzlei Beispiel & Partner", "kanzlei.example", 14, 90, false, false, "HH-"),
    ];

    public static async Task CreateAsync(IServiceProvider services, BastionDbContext db, DemoData.World w)
    {
        var (client, tenants, checks) = (services.GetRequiredService<M365Client>(), services.GetRequiredService<M365Tenants>(), services.GetRequiredService<CheckService>());
        foreach (var p in Plans)
        {
            var read = w.Now.AddMinutes(-(40 + p.First));
            M365TenantEntity t = new()
            {
                Id = DemoData.Id("m365:" + p.Key), CustomerId = w.Customers.First(c => c.Name == p.Customer).Id, Name = p.Name, Directory = DemoData.Id("directory:" + p.Key).ToString(), Organization = p.Key == "sued" ? "Demo Logistik Süd GmbH" : p.Customer, Domain = p.Domain,
                App = DemoData.Id("app:" + p.Key).ToString(), Service = p.Rich ? DemoData.Id("service:" + p.Key).ToString() : "", Secret = client.Seal("nur-zum-schein"), SecretUntil = DateOnly.FromDateTime(w.Now.UtcDateTime.AddDays(p.Rich ? 700 : 240)), Exchange = p.Rich, Manage = p.Rich, Granted = p.Rich, EmergencyJson = p.Rich ? M365Target.Write(new[] { DemoData.Id($"m365:{p.Key}:user:notfall").ToString() }) : "[]", BackupNote = p.Calm ? "Beispiel Backup auf dem NAS" : "",
                CreatedUtc = w.Now.AddDays(-90), CreatedBy = w.Admin.Username, ConnectedUtc = w.Now.AddDays(-90), ConnectedAs = p.Rich ? $"admin@{p.Domain}" : "", ReadUtc = read,
            };
            db.M365Tenants.Add(t);
            foreach (var (area, data) in Areas(p, w, read)) db.M365Areas.Add(new() { TenantId = t.Id, Kind = area, AtUtc = read, TriedUtc = read, DataJson = JsonSerializer.Serialize<object>(data, M365Areas.Json), SummaryJson = M365Summary.Of(area, JsonSerializer.Serialize<object>(data, M365Areas.Json), read) });
            if (p.Rich) Managed(db, p, t, w);
            foreach (var id in p.Rich ? [.. M365Sensor.Standard, M365AlertSensor.Key, M365RuleSensor.Key, M365EmergencySensor.Key, "m365-target"] : M365Sensor.Standard)
                if (tenants.Preset(id, t.Id, w.Admin.Username, w.Now.AddDays(-90)) is { } check) { check.Id = DemoData.Id($"check:m365:{p.Key}:{id}"); db.Checks.Add(check); }
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        checks.Touch();
        // Gemessen wird wie im echten Betrieb. Der Verlauf davor war gleich, nur der Alarm ist schon etwas älter.
        foreach (var (id, list) in await checks.ForTenantsAsync(db, db.M365Tenants, default))
        {
            await services.GetRequiredService<ServerCheckService>().RunAsync(id, false, [.. list.Where(c => c.Runs).Select(c => c.Check)], false, default);
            foreach (var r in await db.CheckResults.AsNoTracking().Where(r => r.DeviceId == id).ToListAsync())
                for (var i = 1; i <= 28; i++)
                    db.CheckResults.Add(new() { CheckId = r.CheckId, DeviceId = id, AtUtc = r.AtUtc.AddHours(-6 * i), Status = r.Status, Message = r.Message, ValuesJson = r.ValuesJson, DurationMs = r.DurationMs, Detail = r.Detail });
            await db.SaveChangesAsync();
            await db.CheckAlarms.Where(a => a.DeviceId == id && a.EndedUtc == null).ExecuteUpdateAsync(s => s.SetProperty(a => a.StartedUtc, w.Now.AddDays(-7)));
            db.ChangeTracker.Clear();
        }
    }

    private static Dictionary<string, M365AreaData> Areas(Plan p, DemoData.World w, DateTimeOffset now)
    {
        var rnd = new Random(p.First + 7);
        string[] departments = ["Disposition", "Buchhaltung", "Lager", "Vertrieb", "Geschäftsleitung", "Einkauf"], jobs = ["Sachbearbeitung", "Teamleitung", "Assistenz", "Leitung"];
        string Key(string what) => DemoData.Id($"m365:{p.Key}:{what}").ToString();
        DateOnly Day(int ago) => DateOnly.FromDateTime(now.UtcDateTime.AddDays(-ago));

        // ---- Benutzer ----
        var premium = new M365Sku(Key("sku:premium"), "SPB", M365Skus.Name("SPB"), p.People + 2, p.People - 3, 0, 0, false);
        var basic = new M365Sku(Key("sku:basic"), "O365_BUSINESS_ESSENTIALS", M365Skus.Name("O365_BUSINESS_ESSENTIALS"), 5, 3, 0, 0, false);
        var flow = new M365Sku(Key("sku:flow"), "FLOW_FREE", M365Skus.Name("FLOW_FREE"), 10000, 6, 0, 0, true);
        M365Users users = new() { SignIns = p.Rich };
        if (!p.Rich) users.Notes.Add("Die letzte Anmeldung zeigt Microsoft nur mit Entra ID P1 beim Kunden.");
        var machines = w.Machines.Where(m => m.Name.StartsWith(p.Machines, StringComparison.Ordinal) && !m.IsServer).ToList();
        HashSet<string> taken = [];
        for (var i = 0; users.Users.Count < p.People; i++)
        {
            var (first, last) = i < machines.Count ? machines[i].User : DemoMachine.Person(p.First + i);
            var upn = $"{DemoMachine.Account(first, last)}@{p.Domain}";
            if (!taken.Add(upn)) continue;
            var n = users.Users.Count;
            var enabled = n % 15 != 11;
            users.Users.Add(new(Key("user:" + upn), $"{first} {last}", upn, upn, enabled, false, p.Key == "logistik", now.AddDays(-1200 + n * 11), !p.Rich ? null : !enabled ? now.AddDays(-140) : n % 17 == 9 ? now.AddDays(-120) : now.AddHours(-(1 + n * 3 % 70)),
                departments[n % departments.Length], jobs[n % jobs.Length], n < premium.Used ? [premium.Id] : [basic.Id]) { Location = "DE", AdDomain = p.Key == "logistik" ? p.Domain : null, AdName = p.Key == "logistik" ? DemoMachine.Account(first, last) : null, AdSync = p.Key == "logistik" ? now.AddMinutes(-12) : null });
        }
        users.Users.Add(new(Key("user:admin"), "Administrator", $"admin@{p.Domain}", null, true, false, false, now.AddDays(-1500), p.Rich ? now.AddDays(-2) : null, null, null, []));
        if (p.Rich) users.Users.Add(new(Key("user:notfall"), "Notfallzugang", $"notfall@{p.Domain}", null, true, false, false, now.AddDays(-600), now.AddDays(-190), null, null, []));
        if (!p.Calm) users.Users.Add(new(Key("guest:offen"), "Messebau Muster", $"messebau.muster_extern.example#EXT#@{p.Domain}", "messebau.muster@extern.example", true, true, false, now.AddDays(-75), null, null, null, []) { Invited = true });
        foreach (var guest in new[] { "Partner Spedition", "Steuerberatung Vorlage" })
            users.Users.Add(new(Key("guest:" + guest), guest, $"{guest.ToLowerInvariant().Replace(' ', '.')}_extern.example#EXT#@{p.Domain}", $"{guest.ToLowerInvariant().Replace(' ', '.')}@extern.example", true, true, false, now.AddDays(-300), p.Rich ? now.AddDays(-20) : null, null, null, []));
        var all = users.Users;
        var staff = all.Where(u => !u.Guest).ToList();
        (string Name, string Kind, bool Team, int Count, int Guests, int Owners)[] groups = [("Alle Mitarbeiter", "dynamic", false, staff.Count, 0, 1), ("Disposition", "m365", true, 9, 1, 2), ("Projekt Lagerumbau", "m365", true, 6, 1, p.Calm ? 1 : 0), ("Buchhaltung", "security", false, 4, 0, 1), ("info", "list", false, 5, 0, 1), ("VPN-Zugang", "security", false, 12, 0, 1)];
        foreach (var (g, i) in groups.Select((g, i) => (g, i)))
        {
            var address = g.Kind is "m365" or "list" ? $"{g.Name.ToLowerInvariant().Replace(' ', '-')}@{p.Domain}" : null;
            users.Groups.Add(new(Key("group:" + g.Name), g.Name, g.Kind, address, g.Team, g.Kind == "dynamic", p.Key == "logistik" && g.Kind == "security", g.Kind == "m365" ? "Private" : null, now.AddDays(-900 + i * 80)) { Members = g.Count + g.Guests, Guests = g.Guests, Owners = [.. staff.Skip(i).Take(g.Owners).Select(u => u.Name)] });
            foreach (var u in staff.Skip(i).Take(g.Count)) u.Groups = [.. u.Groups, i];
        }
        void Admin(M365User u, string role, bool global) { u.Roles = [.. u.Roles, role]; users.Admins.Add(new(u.Id, u.Name, u.Upn, "user", role, global)); }
        var admin = staff.First(u => u.Name == "Administrator");
        Admin(admin, "Globaler Administrator", true);
        if (p.Rich) Admin(staff[^1], "Globaler Administrator", true);
        Admin(staff[0], "Globaler Administrator", true);
        Admin(staff[4], "Benutzeradministrator", false);
        Admin(staff[7], "Exchange-Administrator", false);
        users.Admins.Add(new(Key("service"), p.Rich ? M365Tenants.ManageName : M365Tenants.AppName, null, "app", "Globaler Leser", false));

        // ---- Sicherheit ----
        M365Tip Tip(string title, string service, double points, double max, string fix) => new(title, service, points, max, "https://security.microsoft.com/securescore", fix);
        M365Security security = new()
        {
            Defaults = !p.Rich,
            Score = new(p.Rich ? p.Calm ? 214 : 171.5 : 88, p.Rich ? 262 : 190, now.AddHours(-9),
            [
                Tip("Ensure multifactor authentication is enabled for all users", "Entra ID", p.Calm ? 9 : 7.5, 9, "Richte für alle Benutzer eine Regel ein, die Mehrfaktor verlangt."), Tip("Ensure all users can complete multifactor authentication", "Entra ID", p.Calm ? 9 : 8, 9, "Fordere die übrigen Benutzer auf, eine Methode einzurichten."),
                Tip("Enable policy to block legacy authentication", "Entra ID", 8, 8, "Ist schon erledigt."), Tip("Ensure that DKIM is enabled for all Exchange Online domains", "Exchange", p.Calm ? 5 : 0, 5, "Schalte DKIM im Defender-Portal ein und lege die beiden Einträge im DNS an."),
                Tip("Ensure Safe Links for Office applications is enabled", "Defender", p.Rich ? 9 : 0, 9, "Lege im Defender-Portal eine Richtlinie für sichere Links an."), Tip("Designate fewer than five global admins", "Entra ID", 1, 1, "Ist schon erledigt."), Tip("Limit external sharing in SharePoint", "SharePoint", 0, 3, "Erlaube Freigaben nur für vorhandene Gäste."),
            ]),
        };
        if (p.Rich)
        {
            (security.Basics, security.SmtpAuth) = (new(!p.Calm, !p.Calm, p.Calm ? "admins" : "members", false), !p.Calm);
            security.Mfa = [.. all.Select((u, i) => { var on = p.Calm || u.Guest || i % 9 != 4 && u != staff[7]; return new M365Mfa(u.Id, u.Name, u.Upn, u.Roles.Count > 0, u.Guest, on, on ? i % 3 == 0 ? ["microsoftAuthenticatorPush", "mobilePhone"] : ["microsoftAuthenticatorPush"] : []) { Enabled = u.Enabled }; })];
            security.Policies = [new("Mehrfaktor für alle", "enabled", true, 0, 0, 1, true, 0, ["mfa"], now.AddDays(-200)), new("Alte Anmeldearten sperren", "enabled", true, 0, 0, 0, true, 0, ["block"], now.AddDays(-380)) { Legacy = true }, new("Nur verwaltete Geräte für SharePoint", "report", false, 0, 2, 0, false, 1, ["compliantDevice"], now.AddDays(-12))];
            security.Risks = p.Calm ? [] : [new(Key("risk:1"), now.AddHours(-31), staff[5].Name, staff[5].Upn, "unlikelyTravel", "medium", "atRisk", "198.51.100.200", "Lissabon", "PT"), new(Key("risk:2"), now.AddDays(-6), staff[8].Name, staff[8].Upn, "unfamiliarFeatures", "low", "remediated", "203.0.113.190", "Köln", "DE")];
            security.RiskyUsers = p.Calm ? [] : [new(staff[5].Name, staff[5].Upn, "medium", "atRisk", now.AddHours(-31))];
        }
        else security.Notes.AddRange(["Mehrfaktor je Benutzer: Dafür braucht der Kunde Entra ID P1.", "Verdächtige Anmeldungen: Dafür braucht der Kunde Entra ID P1.", "Gefährdete Konten: Dafür braucht der Kunde Entra ID P2.", "Regeln für den Zugriff: Dafür braucht der Kunde Entra ID P1."]);

        // ---- Lizenzen ----
        M365Licenses licenses = new() { Skus = [premium, basic, flow], Terms = [new("SPB", premium.Name, premium.Bought, "Enabled", false, now.AddDays(p.Calm ? 210 : 19), now.AddDays(-700)), new("O365_BUSINESS_ESSENTIALS", basic.Name, 5, "Enabled", false, now.AddDays(143), now.AddDays(-222)), new("O365_BUSINESS_ESSENTIALS", basic.Name, 5, "Suspended", false, now.AddDays(27), now.AddDays(-950))] };
        licenses.Idle.AddRange(p.Calm ? [] : staff.Where(u => !u.Enabled && u.Skus.Count > 0).Select(u => new M365Idle(u.Name, u.Upn, [.. u.Skus.Select(s => s == premium.Id ? premium.Name : basic.Name)]) { Id = u.Id }));

        // ---- Postfächer ----
        M365Mailboxes mail = new()
        {
            Boxes = [.. staff.Where(u => u.Skus.Count > 0).Select((u, i) => new M365Mailbox(u.Name, u.Upn, "user", !p.Calm && i == 3 ? (long)(98.6 * Gb) : !p.Calm && i == 8 ? (long)(91.3 * Gb) : rnd.Next(700, 38000) * Mb, 99 * Gb, rnd.Next(2_000, 90_000), i % 6 == 0, Day(u.Enabled ? i % 3 : 140), DateOnly.FromDateTime(u.Created!.Value.UtcDateTime))),
                .. new[] { "info", "bewerbung", "rechnung" }.Select((n, i) => new M365Mailbox(n, $"{n}@{p.Domain}", "shared", rnd.Next(300, 21000) * Mb, 49 * Gb, rnd.Next(900, 40_000), false, Day(i), Day(900))), new("Besprechungsraum", $"raum@{p.Domain}", "room", 41 * Mb, 49 * Gb, 380, false, Day(1), Day(700))],
            Forwards = p.Calm ? [] : [new(staff[6].Name, staff[6].Upn, "privat@extern.example", "rule", true, true, true), new("bewerbung", $"bewerbung@{p.Domain}", staff[4].Upn, p.Rich ? "mailbox" : "rule", false, true, true)],
        };
        // In der Zentrale läuft Microsoft 365 Backup, aber erst für einen Teil der Postfächer.
        if (p.Rich && !p.Calm) foreach (var b in mail.Boxes.Take(30)) b.Safe = true;
        M365Rules rules = new() { Rules = p.Calm ? [] : [new("r1", staff[6].Id, staff[6].Name, staff[6].Upn, "..", true, 2, ["hide", "read", "out"], ["words", "name", "folder", "away"], ["privat@extern.example"]) { Folder = "RSS-Feeds" }, new("r2", staff[2].Id, staff[2].Name, staff[2].Upn, "Newsletter weg", true, 1, ["delete"], [], [])] };
        M365Guard guard = new();

        // ---- Speicher und Teams ----
        M365Storage storage = new()
        {
            Sharing = p.Calm ? "existing" : "anyone", Teams = [.. users.Groups.Where(g => g.Team).Select(g => new M365Team(g.Name, g.Mail, g.Visibility, g.Owners, g.Members, g.Guests, g.Created))],
            Drives = [.. staff.Where(u => u.Skus.Count > 0).Select((u, i) => new M365Drive(u.Name, u.Upn, i == 5 && !p.Calm ? (long)(0.94 * Tb) : rnd.Next(200, 180_000) * Mb, Tb, rnd.Next(120, 42_000), Day(u.Enabled ? i % 4 : 140)))],
            Sites = [new("Firmenwebsite", $"https://{p.Domain.Split('.')[0]}.sharepoint.example/", staff[0].Name, 3 * Gb, 25 * Tb, 910, Day(4), "Communication Site", null, null), new("Disposition", $"https://{p.Domain.Split('.')[0]}.sharepoint.example/sites/disposition", staff[1].Name, 214 * Gb, 25 * Tb, 38_400, Day(0), "Group", null, null), new("Projekt Lagerumbau", $"https://{p.Domain.Split('.')[0]}.sharepoint.example/sites/lagerumbau", staff[2].Name, 41 * Gb, 25 * Tb, 2_210, Day(63), "Group", null, null)],
        };

        // ---- Geräte: die aus Bastion, zwei PCs ohne Agent und Handys ----
        M365Devices devices = new() { Intune = p.Rich };
        if (!p.Rich) devices.Notes.Add("Geräte aus Intune: Dafür braucht der Kunde Intune.");
        void Device(string name, string os, string version, string join, int hours, string compliance, string? user, string maker, string model, bool own = false)
            => devices.Devices.Add(new(Key("device:" + name), name, os, version, join, true, p.Rich, now.AddHours(-hours), p.Rich ? compliance : null, p.Rich ? "SN" + Key("serial:" + name)[..8].ToUpperInvariant() : null, user, p.Rich ? maker : null, p.Rich ? model : null, p.Rich ? compliance == "compliant" : null, p.Rich ? own : null, now.AddDays(-420)) { Upn = user, Intune = p.Rich ? Key("intune:" + name) : null });
        foreach (var (m, i) in machines.Select((m, i) => (m, i))) Device(m.Name, m.Mac ? "macOS" : "Windows", m.Mac ? "26.1" : "10.0.26100", p.Key == "logistik" ? "hybrid" : "entra", m.OfflineHours + 2, i % 5 == 3 ? "noncompliant" : "compliant", staff[i % staff.Count].Upn, m.Maker, m.Model);
        if (!p.Calm) { Device(p.Machines + "NB-NEU", "Windows", "10.0.26200", "entra", 5, "compliant", staff[9].Upn, "Beispiel Computer", "ThinBook 14 G7"); Device(p.Machines + "PC-LAGER", "Windows", "10.0.19045", "entra", 30, "noncompliant", staff[10].Upn, "Beispiel Computer", "OfficeDesk 3040"); }
        for (var i = 0; i < 5; i++) Device($"Handy {staff[i].Name.Split(' ')[0]}", i % 2 == 0 ? "iOS" : "Android", i % 2 == 0 ? "26.2" : "16", "registered", 3 + i, "compliant", staff[i].Upn, i % 2 == 0 ? "Apple" : "Beispiel Mobil", i % 2 == 0 ? "iPhone 16" : "Mobil 12", own: i > 2);

        // ---- Apps ----
        M365Apps apps = new()
        {
            Apps = [new(Key("app:bastion"), p.Rich ? M365Tenants.ManageName : M365Tenants.AppName, true, true, null, false, now.AddDays(-90), [new("Bastion RMM", now.AddDays(700), false)], ["User.Read.All", "Directory.Read.All", "Reports.Read.All"], [], false),
                new(Key("app:scan"), "Scanner im Lager", true, true, null, false, now.AddDays(-690), [new("Mailversand", now.AddDays(p.Calm ? 320 : 12), true)], ["Mail.Send"], [], false) { Strong = true },
                new(Key("app:backup"), "Datensicherung Cloud", false, true, "Beispiel Backup GmbH", true, now.AddDays(-500), [], ["Mail.Read", "Files.Read.All", "Sites.Read.All"], [], true) { Strong = true },
                new(Key("app:sign"), "Unterschrift Online", false, true, "Vorlage Software AG", true, now.AddDays(-210), [], [], ["User.Read", "Files.ReadWrite"], false),
                new(Key("app:zeit"), "Zeiterfassung Alt", true, false, null, false, now.AddDays(-1100), [new("Geheimnis 2024", now.AddDays(-80), true)], ["User.Read.All"], [], false)],
        };

        // ---- Störungen ----
        M365Health health = new()
        {
            Services = [.. new[] { "Exchange Online", "Microsoft Teams", "SharePoint Online", "OneDrive for Business", "Microsoft Entra", "Microsoft Intune", "Microsoft 365 apps" }.Select(s => new M365Service(s, s == "Microsoft Teams" ? "serviceDegradation" : "serviceOperational"))],
            Issues = [new("TM000001", "Some users may be unable to join meetings from the desktop app", "Microsoft Teams", "Teams Components", true, "serviceDegradation", now.AddHours(-5), now.AddHours(-1), "Affected users may see an error when joining a scheduled meeting. The web app is not affected."), new("EX000002", "Delayed message trace results", "Exchange Online", "Management and Provisioning", false, "investigating", now.AddDays(-2), now.AddHours(-20), "Admins may see message trace results with a delay.")],
            Messages = [new("MC000001", "Action required: Update applications that use legacy SMTP sign-in", "preventOrFixIssue", ["Exchange Online"], true, now.AddDays(24), now.AddDays(-20), now.AddDays(-3)), new("MC000002", "New meeting recap in Microsoft Teams", "stayInformed", ["Microsoft Teams"], false, null, now.AddDays(-6), now.AddDays(-6)), new("MC000003", "Changes to default sharing links in OneDrive and SharePoint", "planForChange", ["OneDrive for Business", "SharePoint Online"], true, now.AddDays(70), now.AddDays(-11), now.AddDays(-11))],
        };

        // ---- Domains ----
        M365Domains domains = new()
        {
            Domains = [new(p.Domain, true, true, false, false, true, M365Reader.Spf(["v=spf1 include:spf.protection.outlook.com -all"]), p.Calm ? new("ok", "Eingerichtet") : new("warn", "Fehlt. Ausgehende E-Mails sind nicht mit der eigenen Domain unterschrieben. Einschalten im Defender-Portal unter E-Mail-Authentifizierung."), M365Reader.Dmarc([p.Calm ? "v=DMARC1; p=reject; rua=mailto:dmarc@" + p.Domain : "v=DMARC1; p=none"])),
                new($"{p.Domain.Split('.')[0]}.onmicrosoft.example", true, false, true, false, false, null, null, null)],
        };
        return new() { [M365Areas.Users] = users, [M365Areas.Security] = security, [M365Areas.Licenses] = licenses, [M365Areas.Mailboxes] = mail, [M365Areas.Rules] = rules, [M365Areas.Guard] = guard, [M365Areas.Storage] = storage, [M365Areas.Devices] = devices, [M365Areas.Apps] = apps, [M365Areas.Health] = health, [M365Areas.Domains] = domains, [M365Areas.Alerts] = Alerts(p, staff, machines.FirstOrDefault()?.Name, now), [M365Areas.Audit] = Audit(p, staff, now) };
    }

    private static M365Alerts Alerts(Plan p, List<M365User> staff, string? pc, DateTimeOffset now)
    {
        M365Alerts data = new();
        if (!p.Rich) { data.Closed[M365Reader.AlertRight] = "other"; data.Notes.Add("Meldungen von Defender: Microsoft gibt das nicht heraus."); return data; }
        data.Alerts =
        [
            .. p.Calm ? Array.Empty<M365Alert>() : [new("da1", "Suspicious inbox manipulation rule", "A suspicious inbox rule was set on a user's inbox. This may indicate that the user account is compromised.", "medium", "new", "DefenseEvasion", "Defender for Cloud Apps", now.AddHours(-7), now.AddHours(-6), null, "Prüfe die Regel mit dem Benutzer. Kennt er sie nicht, setze sein Kennwort zurück und lösche sie.", "https://security.microsoft.com/alerts", [staff[6].Upn])],
            new("da2", "Email messages containing malicious URL removed after delivery", "Emails with malicious URL that were delivered and later removed.", "informational", "resolved", "InitialAccess", "Defender for Office 365", now.AddDays(-3), now.AddDays(-3), null, null, "https://security.microsoft.com/alerts", [staff[2].Upn, staff[3].Upn]),
            new("da3", "'EICAR_Test_File' malware was prevented", "Malware and unwanted software are undesirable applications that perform annoying, disruptive, or harmful actions on affected machines.", "low", "resolved", "Malware", "Defender for Endpoint", now.AddDays(-9), now.AddDays(-8), "Automation", null, "https://security.microsoft.com/alerts", [pc ?? "PC"]),
        ];
        return data;
    }

    private static M365Audit Audit(Plan p, List<M365User> staff, DateTimeOffset now)
    {
        var admin = staff.First(u => u.Name == "Administrator");
        M365Change One(string id, double hours, string activity, string category, string service, bool app, M365ChangeTarget[] targets, bool ok = true) => new(id, now.AddHours(-hours), activity, category, service, ok, ok ? null : "Insufficient privileges", app ? "Microsoft Intune" : admin.Name, app ? null : admin.Upn, app, app ? null : "203.0.113.17", targets);
        return new()
        {
            Changes =
            [
                One("au1", 3, "Update user", "UserManagement", "Core Directory", false, [new(staff[3].Upn, "User", [new("Department", "Lager", "Vertrieb")])]), One("au2", 3.1, "Add member to group", "GroupManagement", "Core Directory", false, [new(staff[3].Upn, "User", []), new("Projekt Lagerumbau", "Group", [])]),
                One("au3", 22, "Change user license", "UserManagement", "Core Directory", false, [new(staff[9].Upn, "User", [])]), One("au4", 27, "Update device", "Device", "Core Directory", true, [new(p.Machines + "NB-NEU", "Device", [new("IsCompliant", null, "true")])]),
                One("au5", 52, "Reset user password", "UserManagement", "Core Directory", false, [new(staff[1].Upn, "User", [])]), One("au6", 98, "Add app role assignment to service principal", "ApplicationManagement", "Core Directory", false, [new("Scanner im Lager", "ServicePrincipal", [new("AppRole.Value", null, "Mail.Send")])], ok: false),
            ],
        };
    }

    /// <summary>Verlauf und Vorlagen für die, die Bastion verwalten darf.</summary>
    private static void Managed(BastionDbContext db, Plan p, M365TenantEntity t, DemoData.World w)
    {
        Guid Key(string what) => DemoData.Id($"m365:{p.Key}:{what}");
        void Run(string kind, string subject, double hours, string state, params M365Step[] steps) => db.M365Runs.Add(new()
        {
            Id = Key("run:" + kind), TenantId = t.Id, Kind = kind, Subject = subject, State = state, By = w.Admin.Username, StartedUtc = w.Now.AddHours(-hours), FinishedUtc = w.Now.AddHours(-hours).AddSeconds(14), StepsJson = JsonSerializer.Serialize(steps, M365Areas.Json),
        });
        Run("user.leave", "Kim Beispiel", 50, M365RunEntity.Ok, new("Konto prüfen", M365Step.Ok), new("Anmeldung sperren", M365Step.Ok), new("Überall abmelden", M365Step.Ok), new("Postfach in ein freigegebenes umwandeln", M365Step.Ok), new("Lizenzen freigeben", M365Step.Ok));
        Run("user.create", "Lea Vorlage", 98, M365RunEntity.Partly, new($"Konto lea.vorlage@{p.Domain} anlegen", M365Step.Ok), new($"Lizenzen zuweisen: {M365Skus.Name("SPB")}", M365Step.Ok), new("In „Buchhaltung“ aufnehmen", M365Step.Failed, "Diese Gruppe kommt aus dem eigenen Active Directory. Ändere sie dort."));
        db.M365Templates.Add(new() { Id = Key("template"), TenantId = t.Id, Name = "Büro", UpdatedBy = w.Admin.Username, UpdatedUtc = w.Now.AddDays(-40), DataJson = JsonSerializer.Serialize(new M365Template { Skus = [Key("sku:premium")], Groups = [Key("group:Disposition"), Key("group:info")], Department = "Disposition", Title = "Sachbearbeitung", Domain = p.Domain, Location = "DE" }, M365Areas.Json) });
    }
}
