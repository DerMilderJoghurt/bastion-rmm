using System.Globalization;
using System.Text.Json;
using Bastion.Server.AdminPasswords;
using Bastion.Server.Agents;
using Bastion.Server.Chat;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Discovery;
using Bastion.Server.Queue;
using Bastion.Server.RustDesk;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Demo;

/// <summary>Was in den letzten Wochen geschehen ist: Verfügbarkeit, Activity Feed, Zeiten, Chats, Änderungen, Speedtests und vorgemerkte Aufträge.</summary>
internal static class DemoHistory
{
    public static async Task CreateAsync(IServiceProvider services, BastionDbContext db, DemoData.World w)
    {
        // Ein Import von eben hat lauter Änderungen von „gerade“ hinterlassen, die Geschichte steht hier.
        await db.DeviceChanges.ExecuteDeleteAsync();
        await db.AuditLog.ExecuteDeleteAsync();
        foreach (var m in w.Machines) Availability(db, m, w.Now);
        LineOutages(db, w);
        await SessionsAsync(db, w);
        await OfflineAsync(db, w);
        Logs(db, w);
        Changes(db, w);
        SpeedTests(db, w);
        Activity(db, w);
        Work(db, w);
        await db.SaveChangesAsync();
        await ChatsAsync(db, w);
        Notices(db, w);
        await PasswordsAsync(services, db, w);
        Groups(services, db, w);
        await RustDeskAsync(services, db, w);
        Queue(services, db, w);
        await db.SaveChangesAsync();
        await DemoInstallErrors.CreateAsync(db, w);
        await DemoPackages.CreateAsync(services, db, w);
        foreach (var name in new[] { "HAN-DC-01", "DO-DC-01", "HL-SRV-01" })
        {
            var m = w.Machine(name);
            var scan = DemoNetworkDevices.Scan(m, w.Now.AddHours(-20), w.Now.AddHours(-20).AddSeconds(74), "demo-" + name);
            var known = scan.Hosts.ToDictionary(NetworkScans.Key, h => w.Now.AddDays(-60));
            var added = scan.Hosts.Where(h => h.Name is null).Select(NetworkScans.Key).ToList();
            foreach (var key in added) known[key] = w.Now.AddHours(-20);
            db.AgentSnapshots.Add(new() { AgentId = m.Id, Kind = AgentActions.NetScan, AtUtc = w.Now.AddHours(-20), DataJson = JsonSerializer.Serialize(new StoredScan(scan, known, added)) });
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    /// <summary>Wer schon lange fehlt oder ausgefallen ist, hat sich nicht abgemeldet.</summary>
    private static string? OfflineKind(DemoMachine m) => m.OfflineHours > 200 || m.Name is "BS-SRV-01" or "KS-SRV-01" ? null : ShutdownKind.Shutdown;

    private static void Availability(BastionDbContext db, DemoMachine m, DateTimeOffset now)
    {
        var random = new Random(m.Index * 7919 + 1);
        var end = m.Online ? now : now.AddHours(-m.OfflineHours);
        // Arbeitsplätze werden abends heruntergefahren, nur ab und zu bricht die Verbindung ohne Ankündigung ab.
        void Add(DateTimeOffset from, DateTimeOffset? to, string? kind = null) => db.Availability.Add(new() { AgentId = m.Id, StartUtc = from, EndUtc = to, EndKind = to is null ? null : to == end ? OfflineKind(m) : kind });
        if (m.IsServer)
        {
            // Server laufen durch, bis auf Neustarts nach Updates und eine kurze Störung.
            var at = now.AddDays(-90);
            while (at < end)
            {
                var stop = at.AddDays(13 + random.Next(16)).AddMinutes(random.Next(600));
                if (stop >= end) { Add(at, m.Online ? null : end); break; }
                Add(at, stop, ShutdownKind.Restart);
                at = stop.AddMinutes(random.Next(6) == 0 ? 55 + random.Next(200) : 3 + random.Next(6));
            }
            return;
        }
        for (var day = 90; day >= 0; day--)
        {
            var date = now.Date.AddDays(-day);
            var weekend = date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            var always = m.Has("pos") || m.Name.Contains("EMPFANG", StringComparison.Ordinal) || m.Name.Contains("HALLE", StringComparison.Ordinal);
            if (weekend && !always && random.Next(12) > 0 && day > 0) continue;
            var from = new DateTimeOffset(date, TimeSpan.Zero).AddMinutes(always ? 210 + random.Next(20) : 380 + random.Next(80));
            var to = new DateTimeOffset(date, TimeSpan.Zero).AddMinutes(always ? 1230 + random.Next(60) : 930 + random.Next(150));
            if (day == 0)
            {
                // Seit heute früh an. Nachts zeigt die Demo dieselben Geräte online, sonst wäre sie leer.
                if (m.Online) Add(from < now ? from : now.AddHours(-2), null);
                return;
            }
            if (from >= end) return;
            Add(from, to < end ? to : end, random.Next(25) == 0 ? null : ShutdownKind.Shutdown);
        }
    }

    /// <summary>In Dortmund fiel ein paarmal der Anschluss aus, für den Ausfallbericht (ab 0.83.0).</summary>
    private static void LineOutages(BastionDbContext db, DemoData.World w)
    {
        var site = w.Machine("DO-FW-01").Site;
        var here = w.Machines.Where(m => m.Site == site).Select(m => m.Id).ToHashSet();
        foreach (var (days, minute, length) in new[] { (3, 134, 41), (9, 852, 7), (12, 1201, 3), (24, 95, 186) })
        {
            var start = new DateTimeOffset(w.Now.UtcDateTime.Date.AddDays(-days).AddMinutes(minute), TimeSpan.Zero);
            foreach (var a in db.Availability.Local.Where(a => here.Contains(a.AgentId) && a.StartUtc < start && (a.EndUtc == null || a.EndUtc > start.AddMinutes(length + 1))).ToList())
            {
                db.Availability.Add(new() { AgentId = a.AgentId, StartUtc = start.AddMinutes(length).AddSeconds(a.AgentId.ToByteArray()[0] % 50), EndUtc = a.EndUtc, EndKind = a.EndKind });
                (a.EndUtc, a.EndKind) = (start.AddSeconds(a.AgentId.ToByteArray()[1] % 40), null);
            }
        }
    }

    /// <summary>Das Agent-Log, wie es der Server bis zum letzten Kontakt bekommen hat, ein Stück je Tag.</summary>
    private static void Logs(BastionDbContext db, DemoData.World w)
    {
        foreach (var m in w.Machines)
        {
            var until = m.Online ? w.Now : w.Now.AddHours(-m.OfflineHours);
            foreach (var day in DemoLive.Log(m, until, new Dictionary<string, string> { ["lines"] = "1000" }).Output!.Split('\n', StringSplitOptions.RemoveEmptyEntries).GroupBy(l => DateOnly.ParseExact(l.AsSpan(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture)))
            {
                var end = new DateTimeOffset(day.Key.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
                db.AgentLogs.Add(AgentLogs.Fill(new() { AgentId = m.Id, Day = day.Key }, string.Join('\n', day) + "\n", end < until ? end : until));
            }
        }
    }

    private static async Task SessionsAsync(BastionDbContext db, DemoData.World w)
    {
        foreach (var m in w.Machines.Where(m => m.Online))
        {
            List<DeviceSessionDto> users = m.Has("terminal")
                ? [.. Enumerable.Range(0, 9).Select(i => { var (f, l) = DemoMachine.Person(i * 3 + 1); return new DeviceSessionDto($@"LOGISTIK\{DemoMachine.Account(f, l)}", i % 4 == 3 ? SessionStates.Disconnected : SessionStates.Active, w.Now.AddMinutes(-20 - i * 37)); })]
                : m.IsServer ? m.Index % 4 == 1 ? [new(m.Windows ? $@"{m.Authority}\Administrator" : "technik", SessionStates.Disconnected, w.Now.AddHours(-19))] : []
                : [new(DemoInventory.UserOf(m), m.Index % 5 == 3 ? SessionStates.Locked : SessionStates.Active, w.Now.AddMinutes(-12 - m.Index * 9))];
            var json = JsonSerializer.Serialize(new DeviceSessionsDto(users, users.Count == 0 ? w.Now.AddHours(-30 - m.Index) : null));
            await db.Agents.Where(a => a.Id == m.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.SessionsJson, json));
        }
    }

    /// <summary>Der Import hält jedes Gerät für eben gesehen. Bei den ausgeschalteten stimmt das nicht.</summary>
    private static async Task OfflineAsync(BastionDbContext db, DemoData.World w)
    {
        foreach (var m in w.Machines.Where(m => !m.Online))
        {
            var last = w.Now.AddHours(-m.OfflineHours);
            var kind = OfflineKind(m);
            await db.AgentSnapshots.Where(s => s.AgentId == m.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.AtUtc, last));
            await db.Agents.Where(a => a.Id == m.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.LastSeenUtc, last).SetProperty(a => a.LastInventoryUtc, last).SetProperty(a => a.LastUserSeenUtc, last).SetProperty(a => a.SoftwareUtc, last)
                .SetProperty(a => a.ServicesUtc, last).SetProperty(a => a.UsersUtc, last).SetProperty(a => a.HardwareUtc, last).SetProperty(a => a.ShutdownKind, kind).SetProperty(a => a.ShutdownUtc, kind == null ? null : last));
        }
        var maintenance = w.Machine("HAN-SRV-01").Id;
        await MaintenanceAsync(db, w, maintenance, "Umbau der Datensicherung", 30);
        await MaintenanceAsync(db, w, w.Machine("BS-SRV-01").Id, "Umzug in den neuen Serverschrank", 20);
        MaintenancePlans(db, w);
        // Vor einer Woche schon einmal in Wartung und dabei gut zwei Stunden nicht verbunden: kein Ausfall.
        var gone = w.Now.AddDays(-7).AddMinutes(-20);
        if (db.Availability.Local.FirstOrDefault(a => a.AgentId == maintenance && a.StartUtc < gone && (a.EndUtc == null || a.EndUtc > gone.AddHours(3))) is { } running)
        {
            db.MaintenancePeriods.Add(new() { AgentId = maintenance, StartUtc = gone.AddMinutes(-15), EndUtc = gone.AddHours(3) });
            db.Availability.Add(new() { AgentId = maintenance, StartUtc = gone.AddHours(2.2), EndUtc = running.EndUtc, EndKind = running.EndKind });
            (running.EndUtc, running.EndKind) = (gone, null);
        }
        await db.SaveChangesAsync();
        var restart = w.Machine("DO-TS-01").Id;
        await db.Agents.Where(a => a.Id == restart).ExecuteUpdateAsync(s => s.SetProperty(a => a.ScheduledRestartUtc, w.Now.AddDays(2)).SetProperty(a => a.ScheduledRestartBy, "k.probe").SetProperty(a => a.ScheduledRestartMessage, "Der Server startet gleich neu, bitte speichern."));
    }

    /// <summary>Von Hand gesetzte Wartung, die seit drei Stunden läuft.</summary>
    private static async Task MaintenanceAsync(BastionDbContext db, DemoData.World w, Guid agent, string name, int hours)
    {
        DateTimeOffset start = w.Now.AddHours(-3), end = w.Now.AddHours(hours);
        MaintenanceWindowEntity window = new() { Id = Guid.CreateVersion7(), Kind = MaintenanceWindows.Once, Name = name, StartUtc = start, EndUtc = end, CreatedUtc = start, CreatedBy = "t.muster", UpdatedUtc = start, UpdatedBy = "t.muster", Devices = [new() { AgentId = agent }] };
        db.MaintenanceWindows.Add(window);
        db.MaintenancePeriods.Add(new() { AgentId = agent, StartUtc = start, EndUtc = end });
        await db.Agents.Where(a => a.Id == agent).ExecuteUpdateAsync(s => s.SetProperty(a => a.MaintenanceUntilUtc, end).SetProperty(a => a.MaintenanceNote, name).SetProperty(a => a.MaintenanceBy, "t.muster").SetProperty(a => a.MaintenanceSetUtc, start).SetProperty(a => a.MaintenanceWindowId, window.Id));
    }

    /// <summary>Von jeder Art eine: wiederkehrend, geplant, Hot Standby und vergangene Update-Neustarts.</summary>
    private static void MaintenancePlans(BastionDbContext db, DemoData.World w)
    {
        MaintenanceWindowEntity Add(string name, string description, string kind, double age, string by = "t.muster")
        {
            var at = w.Now.AddDays(-age);
            MaintenanceWindowEntity window = new() { Id = Guid.CreateVersion7(), Kind = kind, Name = name, Description = description, CreatedUtc = at, CreatedBy = by, UpdatedUtc = at, UpdatedBy = by };
            db.MaintenanceWindows.Add(window);
            return window;
        }
        Guid Customer(string name) => w.Customers.First(c => c.Name == name).Id;
        var nightly = Add("Nächtliche Datensicherung", "Die Sicherung lastet Server und Leitung aus.", MaintenanceWindows.Daily, 60);
        (nightly.CustomerId, nightly.StartMinute, nightly.Minutes) = (Customer("Muster Metallbau GmbH"), 23 * 60, 120);
        var weekly = Add("Wöchentliche Server-Wartung", "Updates und Neustart der Server", MaintenanceWindows.Weekly, 45, "k.probe");
        (weekly.CustomerId, weekly.Days, weekly.StartMinute, weekly.Minutes, weekly.PauseChecks) = (Customer("Demo Logistik AG"), 32, 22 * 60, 180, true);
        var monthly = Add("Monatliche Kassenumstellung", "", MaintenanceWindows.Monthly, 30, "k.probe");
        (monthly.CustomerId, monthly.MonthDay, monthly.StartMinute, monthly.Minutes) = (Customer("Hotel Zum Testfall"), 1, 4 * 60, 60);
        var planned = Add("Tausch der USV", "Der Elektriker ist ab 18 Uhr da.", MaintenanceWindows.Once, 1);
        (planned.StartUtc, planned.EndUtc) = (w.Now.AddDays(3), w.Now.AddDays(3).AddHours(2));
        planned.Devices.Add(new() { AgentId = w.Machine("DO-TS-01").Id });
        if (w.Machines.Where(m => !m.Online && m.OfflineHours > 24).Take(2).ToList() is { Count: > 0 } away)
        {
            var standby = Add("Notebooks im Lager", "Kommen erst zum nächsten Einsatz wieder ans Netz.", MaintenanceWindows.Standby, 5);
            standby.StartUtc = standby.CreatedUtc;
            standby.Devices.AddRange(away.Select(m => new MaintenanceWindowDeviceEntity { AgentId = m.Id, AwayUtc = standby.StartUtc }));
        }
        foreach (var (name, days) in new[] { ("HAN-SRV-01", 11.3), ("BS-SRV-01", 11.2), ("DO-TS-01", 12.4) })
        {
            var restart = Add(MaintenanceService.UpdateName, MaintenanceService.UpdateText(windows: true), MaintenanceWindows.Once, days, AuditLog.SystemActor);
            var back = restart.CreatedUtc.AddMinutes(9);
            (restart.Origin, restart.UntilBack, restart.StartUtc, restart.EndUtc, restart.EndedUtc) = (MaintenanceWindows.Update, true, restart.CreatedUtc, restart.CreatedUtc + MaintenanceWindows.UpdateLimit, back);
            restart.Devices.Add(new() { AgentId = w.Machine(name).Id, AwayUtc = restart.CreatedUtc.AddMinutes(1), BackUtc = back.AddMinutes(-5), LeftUtc = back });
        }
    }

    private static void Changes(BastionDbContext db, DemoData.World w)
    {
        void Add(DemoMachine m, double days, string area, string kind, string name, string? before, string? after)
        {
            if (days * 24 > m.OfflineHours) db.DeviceChanges.Add(new() { AgentId = m.Id, AtUtc = w.Now.AddDays(-days), Area = area, Kind = kind, Name = name, Before = before, After = after });
        }
        foreach (var m in w.Machines)
        {
            var i = m.Index;
            if (m.Windows)
            {
                Add(m, 2.2 + i % 5, DeviceChanges.Software, DeviceChanges.Changed, "Microsoft Edge", "156.0.4314.62", "159.0.4402.70");
                if (!m.IsServer) Add(m, 6.4 + i % 9, DeviceChanges.Software, DeviceChanges.Changed, "Google Chrome", "156.0.8055.92", "159.0.8154.112");
                if (i % 3 == 0) Add(m, 9 + i % 11, DeviceChanges.Software, DeviceChanges.Added, "Greenshot 1.3.312", null, "1.3.312");
                if (i % 4 == 2) Add(m, 17, DeviceChanges.Software, DeviceChanges.Removed, "Java 8 Update 351", "8.0.3510.10", null);
                if (i % 5 == 1) Add(m, 24, DeviceChanges.Hardware, DeviceChanges.Changed, "BIOS", "1.18.0", "1.21.1");
                if (i % 7 == 3) Add(m, 33, DeviceChanges.Hardware, DeviceChanges.Changed, "Arbeitsspeicher DIMM 2", "8 GB", $"{Math.Max(8, m.Ram / 2)} GB");
                if (m.Laptop) Add(m, 40, DeviceChanges.BitLocker, DeviceChanges.Changed, "Laufwerk C:", "Aus", "An");
                if (i % 6 == 4) Add(m, 1.3, DeviceChanges.Users, DeviceChanges.Added, "bastion-admin", null, "Administrator");
            }
            else if (m.HomeAssistant) Add(m, 21, DeviceChanges.Os, DeviceChanges.Changed, "Betriebssystem", "Home Assistant OS 18.0", "Home Assistant OS 18.1");
            else if (m.Firewall) Add(m, 34, DeviceChanges.Os, DeviceChanges.Changed, "Betriebssystem", "OPNsense 26.7.4", "OPNsense 26.7.5");
            else Add(m, 4 + i % 6, DeviceChanges.Os, DeviceChanges.Changed, m.Mac ? "Betriebssystem" : "Kernel", m.Mac ? "macOS 27.1" : "6.8.0-110-generic", m.Mac ? "macOS 27.3" : "6.8.0-117-generic");
            if (m.Laptop || i % 8 == 0) Add(m, 3.7, DeviceChanges.Ip, DeviceChanges.Changed, m.Laptop ? "WLAN" : "Ethernet", $"10.{20 + m.Site}.10.{180 + i % 40}", m.Ip);
        }
    }

    private static void SpeedTests(BastionDbContext db, DemoData.World w)
    {
        foreach (var name in new[] { "HAN-SRV-01", "HAN-PC-01", "HH-NB-01", "HL-PC-EMPFANG", "DO-TS-01", "DO-NB-01", "KI-PC-BÜRO", "B-MAC-01" })
        {
            var m = w.Machine(name);
            for (var i = 0; i < 7; i++)
            {
                var lan = i % 3 == 2;
                var down = (long)((m.IsServer ? 880 : 210) * 1_000_000L * (1 - (i * 13 + m.Index) % 17 / 60.0) * (lan ? .4 : 1));
                db.SpeedTests.Add(new()
                {
                    Id = $"demo-{m.Index}-{i}", AgentId = m.Id, AtUtc = w.Now.AddDays(-1 - i * 6).AddMinutes(-m.Index * 7), Target = lan ? SpeedTestTargets.Server : SpeedTestTargets.MLab, Streams = i % 2 == 0 ? 4 : 1, Down = down, Up = down / 4, LatencyMs = 11 + (i * 3 + m.Index) % 9,
                    BytesDown = down, BytesUp = down / 4, Place = lan ? null : "Frankfurt, DE", RequestedBy = w.Staff[i % 3].Username,
                });
            }
        }
    }

    private static void Activity(BastionDbContext db, DemoData.World w)
    {
        var people = w.Staff.Take(3).Append(w.Admin).ToList();
        void Log(double hours, int who, string action, DemoMachine? m, string details, string? error = null, double seconds = 0, params AuditChange[] changes)
        {
            var user = who < 0 ? null : people[who % people.Count];
            var customer = m is null ? null : w.CustomerOf(m);
            var at = w.Now.AddHours(-hours);
            db.AuditLog.Add(new()
            {
                TimeUtc = at, UserId = user?.Id, UserName = user?.Username ?? (who == -2 ? AuditLog.AgentActor : AuditLog.SystemActor), Action = action, Target = m?.Name ?? "", TargetType = m is null ? "" : "device", TargetId = m?.Id, AgentId = m?.Id, CustomerId = customer?.Id,
                CustomerName = customer?.Name ?? "", Details = details, Success = error is null, Error = error ?? "", FinishedUtc = seconds > 0 ? at.AddSeconds(seconds) : null, ChangesJson = changes.Length > 0 ? AuditChanges.ToJson(changes) : null, Ip = user is null ? "" : DemoMode.VisitorAddress.ToString(),
            });
        }
        var win = w.Machines.Where(m => m is { Windows: true, IsServer: false, Online: true }).ToList();
        for (var i = 0; i < 150; i++)
        {
            var (h, m) = (.4 + i * 4.3 + i % 7 * .37, win[(i * 7 + 3) % win.Count]);
            switch (i % 15)
            {
                case 0: Log(h, i, "remote.start", m, "Bildschirm 1"); break;
                case 1: Log(h, i, "updates.install", m, "2026-12 Kumulatives Update (KB5135659)", seconds: 640 + i * 3); break;
                case 2: Log(h, i, "service.restart", m, "Druckwarteschlange (Spooler)", seconds: 3); break;
                case 3: Log(h, i, "apps.appupgrade", m, "Google Chrome 156.0.8055.92 → 159.0.8154.112", seconds: 38); break;
                case 4: Log(h, i, "shell.start", m, "PowerShell"); break;
                case 5: Log(h, i, "device.message", m, "An alle angemeldeten Benutzer"); break;
                case 6: Log(h, i, "device.tags", m, "", changes: [new("Tags", "", m.Tags.FirstOrDefault() ?? "Außendienst")]); break;
                case 7: Log(h, i, "adminpassword.view", m, "bastion-admin, gilt jetzt, Grund: Drucker einrichten"); break;
                case 8: Log(h, i, "device.inventory", m, "", seconds: 9); break;
                case 9: Log(h, i, "firewall.rule", m, "Beispiel Zeiterfassung (TCP eingehend) eingeschaltet", seconds: 2); break;
                case 10: Log(h, i, "device.restart", w.Machine("DO-WEB-01"), "sofort"); break;
                case 11: Log(h, -1, "adminpassword.change", m, "bastion-admin: 30 Tage vorbei"); break;
                case 12: Log(h, i, "apps.appinstall", m, "Greenshot 1.3.312", i % 2 == 0 ? "Installation mit Code 1603 beendet" : null, 24); break;
                case 13: Log(h, i, "localuser.create", m, "praktikum, Gruppe Benutzer", seconds: 2); break;
                default: Log(h, i, "device.speedtest", m, "Measurement Lab, mehrere Verbindungen", seconds: 24); break;
            }
        }
        foreach (var (name, i) in w.Machines.Take(30).Select((m, i) => (m, i))) Log(80 + i * .2, -2, "agent.updated", name, "0.79.0 → " + DemoInventory.AgentVersion);
        for (var i = 0; i < 24; i++) Log(1 + i * 19.7, i, "login", null, "");
        Logins(db, w, people);
        Log(27, 0, "docker.restart", w.Machine("DO-WEB-01"), "portal-web", seconds: 4);
        Log(31, 2, "proxmox.snapshot", w.Machine("DO-PVE-01"), "DO-EX-01: vor_update", seconds: 21);
        Log(52, 1, "hyperv.checkpoint", w.Machine("HAN-SRV-01"), "HAN-DC-01: Vor dem Update", seconds: 14);
        Log(53, 1, "backup.start", w.Machine("HAN-BACKUP"), "Veeam Backup & Replication: Freigaben Konstruktion, Normale Sicherung", seconds: 2);
        Log(54, 0, "backup.stop", w.Machine("DO-PBS-01"), "Proxmox Backup Server: Prüfung wöchentlich, sofort", seconds: 1);
        Log(75, 0, "service.start", w.Machine("HL-SRV-01"), "Beispiel Hotelschnittstelle (DemoHotel)", "Der Dienst antwortete nicht rechtzeitig auf die Startanforderung.", 30);
        Log(96, 3, "share.save", w.Machine("HB-SRV-01"), "Befunde", seconds: 3, changes: [new("Rechte", "Benutzer: Lesen", "Praxisteam: Ändern")]);
        Log(29, -1, "device.adopt.auto", win[5], $"{win[5].Name}, zuletzt online {w.Now.AddHours(-30).ToLocalTime():dd.MM.yyyy HH:mm}, Seriennummer und MAC-Adresse stimmen überein");
        Log(3, 0, "device.maintenance", w.Machine("HAN-SRV-01"), "Umbau der Datensicherung");
        Log(120, 3, "settings.general", null, "", changes: [new("Zeitzone", "UTC", "Europe/Berlin")]);
    }

    /// <summary>Anmeldeverlauf und Sperrliste (ab 0.89.0). Alle Adressen sind für Beispiele reserviert.</summary>
    private static void Logins(BastionDbContext db, DemoData.World w, IReadOnlyList<UserEntity> people)
    {
        string[] browsers = ["Edge auf Windows", "Firefox auf Linux", "Safari auf Mac", "Chrome auf Windows"];
        void Add(double hours, UserEntity? user, string name, string result, string details, string ip, string? country, int browser, bool seen = true)
            => db.LoginAttempts.Add(new() { AtUtc = w.Now.AddHours(-hours), UserId = user?.Id, UserName = name, Ip = ip, Country = country, Browser = browsers[browser % browsers.Length], Result = result, Details = details, Seen = seen });
        for (var i = 0; i < 24; i++) Add(1 + i * 19.7, people[i % people.Count], people[i % people.Count].Username, LoginLog.Ok, i % 3 == 0 ? "Passkey „Notebook“ ohne Kennwort" : "Authenticator-App", i % 5 == 2 ? "203.0.113.24" : "10.20.4.15", i % 5 == 2 ? "AT" : null, i % people.Count);
        for (var i = 0; i < 10; i++) Add(3.2 - i * .01, null, i % 3 == 0 ? "root" : i % 3 == 1 ? "administrator" : "test", LoginLog.Failed, "Benutzername oder Passwort falsch", "198.51.100.77", "BR", 3, seen: i < 7);
        Add(2.9, null, "", LoginLog.Blocked, "zu viele fehlgeschlagene Anmeldungen", "198.51.100.77", "BR", 3);
        Add(26, people[1], people[1].Username, LoginLog.Failed, "Zweiter Faktor falsch (Code)", "10.20.4.31", null, 1);
        Add(74, null, "", LoginLog.Blocked, "Land: Vereinigte Staaten", "203.0.113.180", "US", 2);
        db.IpBlocks.Add(new() { Id = Guid.NewGuid(), Address = "198.51.100.77", Note = "10 fehlgeschlagene Anmeldungen in 1 Stunde", Auto = true, CreatedUtc = w.Now.AddHours(-3.1), UntilUtc = w.Now.AddDays(6), Hits = 412, LastHitUtc = w.Now.AddMinutes(-9) });
        db.IpBlocks.Add(new() { Id = Guid.NewGuid(), Address = "203.0.113.128/25", Note = "Portscans", By = people[0].Username, CreatedUtc = w.Now.AddDays(-12), Hits = 1893, LastHitUtc = w.Now.AddHours(-2) });
    }

    private static void Work(BastionDbContext db, DemoData.World w)
    {
        string[] types = [WorkTypes.Remote, WorkTypes.Remote, WorkTypes.Shell, WorkTypes.Files, WorkTypes.Remote, WorkTypes.Background, WorkTypes.Rdp, WorkTypes.Registry, WorkTypes.Events, WorkTypes.RustDesk, WorkTypes.Url];
        var machines = w.Machines.Where(m => m.Online).ToList();
        for (var i = 0; i < 130; i++)
        {
            var m = machines[(i * 11 + 5) % machines.Count];
            var type = m.Windows ? types[i % types.Length] : i % 3 == 0 ? WorkTypes.Files : m.Mac ? WorkTypes.Remote : i % 3 == 1 ? WorkTypes.Ssh : WorkTypes.Shell;
            var user = w.Staff[i % 3];
            // Gearbeitet wird werktags zwischen 7 und 17 Uhr.
            var day = w.Now.Date.AddDays(-i / 4);
            if (day.DayOfWeek == DayOfWeek.Sunday) day = day.AddDays(-2);
            if (day.DayOfWeek == DayOfWeek.Saturday) day = day.AddDays(-1);
            var start = new DateTimeOffset(day, TimeSpan.Zero).AddMinutes(430 + i * 97 % 540);
            var end = start.AddSeconds(150 + i * 337 % 3900);
            if (end > w.Now) continue;
            var customer = w.CustomerOf(m);
            db.WorkTimes.Add(new() { Id = Guid.CreateVersion7(), Type = type, AgentId = m.Id, DeviceName = m.Name, CustomerId = customer.Id, CustomerName = customer.Name, UserId = user.Id, UserName = user.Username, StartUtc = start, SeenUtc = end, EndUtc = end });
        }
    }

    private static async Task ChatsAsync(BastionDbContext db, DemoData.World w)
    {
        async Task Add(string machine, bool done, int owner, params (bool Staff, double Minutes, string Text)[] lines)
        {
            var m = w.Machine(machine);
            var account = DemoInventory.UserOf(m);
            var name = $"{m.User.First} {m.User.Last}";
            var staff = w.Staff[owner];
            var chat = new ChatEntity { Id = Guid.CreateVersion7(), AgentId = m.Id, AccountKey = ChatService.KeyOf(account), Account = account, Name = name, Done = done, OwnerId = lines.Any(l => l.Staff) ? staff.Id : null, OwnerName = lines.Any(l => l.Staff) ? staff.DisplayName : null, CreatedUtc = w.Now.AddMinutes(-lines[0].Minutes), LastUtc = w.Now.AddMinutes(-lines[^1].Minutes), CanAnswer = true };
            db.Chats.Add(chat);
            foreach (var l in lines)
            {
                var message = new ChatMessageEntity { ChatId = chat.Id, Kind = l.Staff ? "staff" : "user", UserId = l.Staff ? staff.Id : null, Author = l.Staff ? staff.DisplayName : name, Text = l.Text, AtUtc = w.Now.AddMinutes(-l.Minutes), ClientId = Guid.CreateVersion7() };
                db.ChatMessages.Add(message);
                await db.SaveChangesAsync();
                chat.LastId = message.Id;
                if (l.Staff) (chat.LastStaffId, chat.StaffReadId) = (message.Id, message.Id); else (chat.LastUserId, chat.ReadId) = (message.Id, message.Id);
                chat.DeliveredId = message.Id;
            }
            if (done) (chat.ReadId, chat.StaffReadId) = (chat.LastId, chat.LastId);
        }
        await Add("HAN-PC-02", false, 0, (false, 34, "Guten Morgen, mein Drucker druckt seit heute früh nur noch leere Seiten."), (true, 31, "Guten Morgen! Ich sehe mir das kurz an. Darf ich mich auf Ihren Rechner schalten?"), (false, 30, "Ja gerne."), (true, 12, "Der Treiber war beschädigt, ich habe ihn neu eingerichtet. Bitte einmal testen."), (false, 4, "Jetzt geht es wieder, vielen Dank!"));
        await Add("DO-PC-02", false, 1, (false, 9, "Hallo, ich komme nicht mehr auf das Laufwerk S:. Es steht da nur „Zugriff verweigert“."));
        await Add("HL-PC-EMPFANG", true, 2, (false, 1500, "Können Sie bitte das Programm für die Zimmerbelegung aktualisieren?"), (true, 1440, "Das ist erledigt, Sie haben jetzt die aktuelle Version."), (false, 1435, "Super, danke."));
        await Add("B-MAC-01", true, 0, (true, 4400, "Auf Ihrem Mac steht ein Update an. Passt es heute ab 17 Uhr?"), (false, 4380, "Ja, da bin ich nicht mehr im Büro."));
        await db.SaveChangesAsync();
    }

    private static void Notices(BastionDbContext db, DemoData.World w)
    {
        var customer = w.CustomerOf(w.Machine("DO-PC-01"));
        var notice = new NoticeEntity { Id = Guid.CreateVersion7(), CustomerId = customer.Id, UserId = w.Staff[2].Id, Author = w.Staff[2].DisplayName, Title = "Wartung am Donnerstag", Text = "Am Donnerstag ab 18 Uhr ist der Terminalserver für etwa eine Stunde nicht erreichbar.", Timeout = 0, Reply = true, SentUtc = w.Now.AddHours(-22) };
        db.Notices.Add(notice);
        foreach (var (m, i) in w.Machines.Where(m => m is { IsServer: false } && m.Site is 5 or 6 or 7).Select((m, i) => (m, i)))
        {
            var account = DemoInventory.UserOf(m);
            var state = !m.Online ? NoticeStates.Waiting : i % 4 == 3 ? NoticeStates.Closed : NoticeStates.Confirmed;
            db.NoticeRecipients.Add(new() { NoticeId = notice.Id, AgentId = m.Id, AccountKey = ChatService.KeyOf(account), Account = account, Name = $"{m.User.First} {m.User.Last}", State = state, AtUtc = w.Now.AddHours(-22).AddMinutes(m.Online ? 2 + i * 7 : 0), ShownUtc = m.Online ? w.Now.AddHours(-22).AddSeconds(4) : null });
        }
    }

    private static async Task PasswordsAsync(IServiceProvider services, BastionDbContext db, DemoData.World w)
    {
        var vault = services.GetRequiredService<PasswordVault>();
        if (!vault.Ready) return;
        var rule = (await services.GetRequiredService<PasswordRules>().ForAsync(db, w.Machines[0].Id, default)).Rule;
        foreach (var m in w.Machines.Where(m => !m.Small))
        {
            var dc = m.Has("dc");
            db.AdminAccounts.Add(new()
            {
                AgentId = m.Id, Account = dc ? "" : rule.AccountFor(m.Platform), State = dc ? AccountStates.DomainController : AccountStates.Ok, Message = dc ? "Domänencontroller haben keine lokalen Konten." : null, CheckedUtc = w.Now.AddHours(-m.OfflineHours), AttemptUtc = w.Now.AddHours(-m.OfflineHours),
                Identity = dc ? null : DemoAreas.Sid(m, 5), Access = dc ? "" : AdminPasswordService.AccessKey(rule, m.Platform, DemoInventory.AgentVersion) ?? "", Active = !dc,
            });
            if (dc) continue;
            var since = w.Now.AddDays(-1 - m.Index % 28);
            for (var i = 0; i < 3; i++)
            {
                var id = Guid.CreateVersion7();
                db.AdminPasswords.Add(new()
                {
                    Id = id, AgentId = m.Id, Account = rule.AccountFor(m.Platform), Secret = vault.Protect(m.Id, PasswordVault.NewPassword(rule.Length)), State = i == 0 ? PasswordStates.Current : PasswordStates.Old, Reason = i == 2 ? AdminPasswordService.FirstReason : "30 Tage vorbei",
                    CreatedUtc = since.AddDays(-30 * i), FromUtc = since.AddDays(-30 * i), ToUtc = i == 0 ? null : since.AddDays(-30 * (i - 1)), EndReason = i == 0 ? null : "30 Tage vorbei",
                });
                if (i == 1 && m.Index % 4 == 0) db.AdminPasswordViews.Add(new() { PasswordId = id, AtUtc = since.AddDays(-9), By = w.Staff[m.Index % 3].Username, Reason = "Drucker einrichten", Copied = true });
            }
        }
    }

    private static void Groups(IServiceProvider services, BastionDbContext db, DemoData.World w)
    {
        var rules = services.GetRequiredService<LocalGroups.GroupRules>();
        foreach (var m in w.Machines.Where(m => !m.Small))
        {
            var reply = DemoDevice.Groups(m);
            db.LocalGroupStates.Add(new() { AgentId = m.Id, State = reply.State, Message = reply.Message, GroupsJson = JsonSerializer.Serialize(reply.Groups ?? [], JsonSerializerOptions.Web), StepsJson = JsonSerializer.Serialize(reply.Steps ?? [], JsonSerializerOptions.Web), CheckedUtc = w.Now.AddHours(-m.OfflineHours),
                AttemptUtc = w.Now.AddHours(-m.OfflineHours), RuleKey = LocalGroups.LocalGroupService.For(m.Platform, rules.Global).Key });
        }
    }

    private static async Task RustDeskAsync(IServiceProvider services, BastionDbContext db, DemoData.World w)
    {
        // Auf einem Beispielserver, damit die Seite vollständig aussieht. In der Demo verbindet sich niemand dorthin.
        var rustDesk = services.GetRequiredService<RustDeskService>();
        await rustDesk.SaveAsync(db, new() { Enabled = true, Host = "rustdesk.systemhaus.example", Key = Convert.ToBase64String(new byte[32]), Access = RustDeskRule.Ask, ServerAccess = RustDeskRule.Unattended }, true, default);
        foreach (var m in w.Machines.Where(m => !m.IsServer && m.Index % 3 == 0 || m.Name is "HL-SRV-01" or "HB-SRV-01"))
        {
            var row = new RustDeskDeviceEntity { AgentId = m.Id, Wanted = true, Own = true, State = RustDeskState.Ready, RustDeskId = (300_000_000 + m.Index * 7_654_321).ToString(), Version = "1.4.3", ReportedUtc = w.Now.AddHours(-m.OfflineHours) };
            rustDesk.NewOwnPassword(row);
            db.RustDeskDevices.Add(row);
        }
    }

    private static void Queue(IServiceProvider services, BastionDbContext db, DemoData.World w)
    {
        var protector = services.GetRequiredService<IDataProtectionProvider>().CreateProtector(ActionQueue.Purpose);
        void Add(string machine, string kind, string action, string details, string permission, int who, Dictionary<string, string> args, string state = QueuedActionEntity.Waiting, string? message = null, double hours = 5)
        {
            var m = w.Machine(machine);
            var at = w.Now.AddHours(-hours);
            var done = state != QueuedActionEntity.Waiting;
            db.QueuedActions.Add(new()
            {
                Id = Guid.CreateVersion7(), AgentId = m.Id, Kind = kind, Action = action, Details = details, Permission = permission, UserId = w.Staff[who].Id, UserName = w.Staff[who].Username, ArgsProtected = done ? null : protector.Protect(JsonSerializer.Serialize(args)),
                CreatedUtc = at, ExpiresUtc = at.AddDays(14), State = state, Message = message, StartedUtc = done ? at.AddHours(2) : null, FinishedUtc = done ? at.AddHours(2.1) : null,
            });
        }
        Add("DO-NB-02", AgentActions.ServiceControl, "service.restart", "Druckwarteschlange (Spooler)", Permissions.ServicesControlRestart, 0, new() { ["name"] = "Spooler", ["op"] = "restart" });
        Add("DO-NB-02", AgentActions.UpdateAction, "updates.install", "Alle verfügbaren Updates", Permissions.UpdatesInstallNow, 1, new() { ["op"] = "install", ["ids"] = "" }, hours: 26);
        Add("M-NB-01", AgentActions.ServiceControl, "service.restart", "Windows-Zeitgeber (W32Time)", Permissions.ServicesControlRestart, 2, new() { ["name"] = "W32Time", ["op"] = "restart" });
        Add("DO-NB-01", AgentActions.ServiceControl, "service.stop", "Beispiel Zeiterfassung (DemoZeit)", Permissions.ServicesControlStop, 0, new(), QueuedActionEntity.Done, "Der Dienst wurde beendet.", 49);
    }
}
