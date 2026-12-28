using System.Globalization;
using Bastion.Sensors;
using Bastion.Server.Assignments;
using Bastion.Server.Checks;
using Bastion.Server.Data;
using Bastion.Server.Sensors;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Demo;

/// <summary>Checks der Demo (ab 0.76.0): zwei Pakete, eins mit Bedingungen, dazu einzelne Checks von Hand und je einer an den Netzwerkgeräten. Gemessen wird nur zum Schein, das aber fortlaufend.</summary>
internal static class DemoChecks
{
    private static readonly NumberFormatInfo Numbers = new() { NumberDecimalSeparator = "," };
    /// <summary>Seitdem antwortet das Gerät hinter „drucker“ nicht mehr.</summary>
    private static readonly DateTimeOffset PrinterOff = DateTimeOffset.UtcNow.AddHours(-5).AddMinutes(-20);

    public static async Task CreateAsync(IServiceProvider services, BastionDbContext db, DemoData.World w)
    {
        var (checks, sensors) = (services.GetRequiredService<CheckService>(), services.GetRequiredService<SensorCatalog>());
        var secrets = services.GetRequiredService<CheckSecrets>();
        if (sensors.Find("ping") is not { } ping) return;
        CheckEntity Check(string id, string name, string address, int minutes = 15, Action<CheckEntity>? more = null)
        {
            var (settings, _) = SensorRules.Settings(ping, new Dictionary<string, string> { ["address"] = address });
            var check = new CheckEntity { Id = DemoData.Id("check:" + id), Sensor = ping.Id, Name = name, IntervalSeconds = minutes * 60, Settings = settings, Limits = SensorRules.UsualLimits(ping), CreatedUtc = w.Now.AddDays(-40), CreatedBy = w.Admin.Username, UpdatedUtc = w.Now.AddDays(-12), UpdatedBy = w.Admin.Username };
            more?.Invoke(check);
            db.Checks.Add(check);
            return check;
        }
        CheckPackageEntity Package(string id, string name, string text, Action<CheckPackageEntity> more)
        {
            var package = new CheckPackageEntity { Id = DemoData.Id("checks:" + id), Name = name, Description = text, CreatedUtc = w.Now.AddDays(-40), CreatedBy = w.Admin.Username, UpdatedUtc = w.Now.AddDays(-12), UpdatedBy = w.Admin.Username };
            more(package);
            db.CheckPackages.Add(package);
            return package;
        }

        var all = Package("basis", "Erreichbarkeit", "Grundausstattung für jedes Gerät", p => p.Everywhere = true);
        Check("internet", "Internet erreichbar", "internet.example.com", more: c => c.PackageId = all.Id);

        static FilterNode If(string field, string cmp, string value) => new() { Op = "and", Items = [new() { Field = field, Cmp = cmp, Value = value }] };
        var (dc, other, rest) = (DemoData.Id("branch:dc"), DemoData.Id("branch:server"), DemoData.Id("branch:else"));
        var server = Package("server", "Server im Netz", "Was ein Server im eigenen Netz erreichen muss", p =>
        {
            p.Rules = [DemoData.Id("rule:Alle Windows-Server")];
            p.Branches = new([new(dc, "Domänencontroller", If("role", "contains", "AD-Domain-Services")), new(other, "Datenbankserver", If("software", "contains", "SQL Server"))], rest);
            p.ExceptionsJson = AssignmentException.Serialize([new(w.Machine("HL-SRV-01").Id, "Betreut der Hotelsoftware-Hersteller", w.Admin.Username, w.Now.AddDays(-12)), new(Note: "Notebooks sind oft unterwegs", By: w.Admin.Username, At: w.Now.AddDays(-12), Kind: "tag", Tag: "Außendienst")]);
        });
        void Inside(string id, string name, string address, int position, Guid? branch, int minutes = 15) => Check(id, name, address, minutes, c => (c.PackageId, c.BranchId, c.Position) = (server.Id, branch, position));
        Inside("gateway", "Router antwortet", "router.example.net", 0, null, 5);
        Inside("dns", "Externer DNS-Server", "dns.example.net", 1, dc);
        Inside("replica", "Zweiter Domänencontroller", "dc2.example.net", 2, dc);
        Inside("sql", "Datenbank am Standort", "sql.example.net", 3, other);
        Inside("files", "Dateiserver antwortet", "files.example.net", 4, rest);

        void Own(string machine, string name, string address, int minutes = 15, Action<CheckEntity>? more = null) => Check(machine + name, name, address, minutes, c => { c.AgentId = w.Machine(machine).Id; more?.Invoke(c); });
        Own("HAN-SRV-01", "Etikettendrucker Halle 2", "drucker.metallbau.example", more: c => c.Confirm = 2);
        Own("HAN-SRV-01", "Verbindung zum Lager Braunschweig", "vpn.metallbau.example", 5);
        Own("DO-DC-01", "Depot Kassel", "vpn-kassel.logistik.example", 5);
        Own("DO-DC-01", "Alter Zeitserver", "zeit.logistik.example", more: c => c.Enabled = false);
        Own("DO-WEB-01", "Kundenportal von innen", "portal.logistik.example", more: c => (c.DetachedFrom, c.DetachedCheckId) = ("Server im Netz", DemoData.Id("check:files")));
        Own("DO-WEB-01", "Internetleitung", "leitung.logistik.example", 1, c => c.Live = true);
        Own("DO-WEB-01", "Zertifikatsserver", "zertifikate.logistik.example", 24 * 60, c => c.DailyAt = [3 * 60]);
        Own("DO-DC-01", "Drucker im Altbau", "drucker-altbau.logistik.example", more: c => c.Silent = true);
        // Fernwartungskarten der Server (ab 0.86.0), die in Dortmund meldet seit zwei Tagen eine Platte.
        var hardware = sensors.Find("hardware");
        List<Guid> cards = [];
        // Was jede Karte beim ersten Mal gezeigt hat (ab 0.92.0). Die im Hotel zeigt seit heute früh ein anderes.
        Dictionary<Guid, CardCertificate> known = [];
        void Card(string machine, string address)
        {
            if (hardware is null) return;
            var (settings, _) = SensorRules.Settings(CheckSecrets.Open(hardware), new Dictionary<string, string> { ["address"] = address, ["user"] = "bastion" });
            settings["password"] = secrets.Seal(hardware, new Dictionary<string, string>(settings) { ["password"] = "nur-zum-schein" }).Secrets["password"];
            cards.Add(w.Machine(machine).Id);
            known[w.Machine(machine).Id] = new(CardCertificate.Place(hardware, settings, address), Certificate(address), w.Now.AddDays(-40));
            Own(machine, "Serverhardware", address, 15, c => (c.Sensor, c.Settings, c.Limits, c.Confirm) = (hardware.Id, settings, SensorRules.UsualLimits(hardware), hardware.Confirm));
        }
        Card("HAN-SRV-01", "ilo-srv01.metallbau.example");
        Card("DO-PVE-01", "idrac-pve01.logistik.example");
        Card("HL-SRV-01", "irmc-srv01.hotel.example");
        // Für den Papierkorb.
        Own("DO-DC-01", "Altes Kassensystem", "kasse-alt.logistik.example", 5, c => (c.DeletedUtc, c.DeletedBy) = (w.Now.AddDays(-6).AddMinutes(-40), w.Admin.Username));
        Own("HAN-SRV-01", "Früherer Internetanschluss", "alt.metallbau.example", more: c => (c.DeletedUtc, c.DeletedBy) = (w.Now.AddDays(-15).AddHours(2), w.Staff[0].Username));
        Own("HL-SRV-01", "Kasse im Restaurant", "drucker-kasse.hotel.example");
        db.CheckOverrides.Add(new() { CheckId = DemoData.Id("check:internet"), AgentId = w.Machine("HAN-PC-HALLE").Id, Paused = true, AtUtc = w.Now.AddDays(-9), By = w.Admin.Username });
        // Pakete aus den mitgelieferten Vorlagen, für jede Art von Gerät eins (ab 0.83.0).
        foreach (var (key, field, value) in new[] { ("opnsense", "class", NetworkDevices.NetworkDeviceKinds.AgentClass), ("switch", "category", "switch"), ("nas", "category", "nas"), ("printer", "category", "printer"), ("ups", "category", "ups"), ("watchguard", "category", "firewall"), ("wlan", "category", "accesspoint") })
        {
            var template = Templates.PackageTemplate.List.First(t => t.Key == key);
            var branch = DemoData.Id("branch:" + key);
            var package = Package(key, template.Name, template.Hint, p => (p.Everywhere, p.Branches) = (true, new([new(branch, template.Name, If(field, "eq", value))])));
            foreach (var (c, i) in template.State(checks, t => t).Checks!.Select((c, i) => (c, i)))
                db.Checks.Add(new() { Id = DemoData.Id($"check:{key}:{i}"), Sensor = c.Sensor!, Name = c.Name!, IntervalSeconds = c.IntervalSeconds, Settings = key == "watchguard" && c.Sensor == key ? new(c.Settings ?? []) { ["traps"] = "error" } : c.Settings ?? [], Limits = c.Limits ?? [], Confirm = c.Confirm, PackageId = package.Id, BranchId = branch, Position = i, CreatedUtc = package.CreatedUtc, CreatedBy = package.CreatedBy, UpdatedUtc = package.UpdatedUtc, UpdatedBy = package.UpdatedBy });
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await checks.SyncPingAsync(db, db.NetworkDevices, w.Admin.Username, default);
        await db.Checks.Where(c => c.Auto).ExecuteUpdateAsync(s => s.SetProperty(c => c.CreatedUtc, w.Now.AddDays(-40)).SetProperty(c => c.UpdatedUtc, w.Now.AddDays(-40)));
        db.ChangeTracker.Clear();
        await checks.LoadAsync(db);

        db.ChangeTracker.AutoDetectChangesEnabled = false;
        var network = (await checks.ForNetworkAsync(db, db.NetworkDevices, default)).Values.Where(n => n.Monitor is not null).Select(n => (n.Device, Monitor: n.Monitor!.Value, n.Checks));
        foreach (var (id, measuredBy, list) in (await checks.ForAsync(db, db.Agents, default)).Select(d => (d.Key, d.Key, d.Value)).Concat(network))
        {
            var machine = w.Machines.First(m => m.Id == measuredBy);
            foreach (var (check, silent) in list.Where(c => c.Runs && c.Check.Sensor is "ping" or "hardware").Select(c => (c.Check, c.Silent)))
            {
                CheckAlarmEntity? alarm = null;
                var state = new CheckStateEntity { CheckId = check.Id, DeviceId = id, Status = CheckStateEntity.Pending };
                // Jedes Gerät misst zu seiner eigenen Zeit. Einzelne Checks reichen für die längeren Zeiträume weiter zurück.
                var last = w.Now.AddHours(-machine.OfflineHours).AddSeconds(-(machine.Index * 37 + check.Name.Length * 11) % check.IntervalSeconds);
                if (check.DailyAt is { } daily) last = DailyClock.Last(last.UtcDateTime, daily, DailyClock.Offsets(TimeZoneInfo.Local, w.Now));
                var count = (check.NetworkDeviceId is not null ? 8 * 3600 : check.AgentId is null ? 25 * 3600 : 74 * 3600) / check.IntervalSeconds;
                var (dto, card) = (CheckService.Describe(check, sensors.Find(check.Sensor)), check.Sensor == "hardware" ? known.GetValueOrDefault(id) : null);
                if (card is not null) dto = dto with { Settings = new Dictionary<string, string>(dto.Settings) { [CardCertificate.Field] = card.Known! } };
                for (var i = count; i >= 0; i--)
                {
                    var r = Measure(sensors, dto, measuredBy, last.AddSeconds(-(double)i * check.IntervalSeconds), manual: false);
                    var row = new CheckResultEntity { CheckId = check.Id, DeviceId = id, AtUtc = Cut(r.AtUtc), Status = (short)r.Status, Message = r.Message, ValuesJson = CheckEntity.Write(r.Values), DurationMs = r.DurationMs, Detail = r.Detail };
                    db.CheckResults.Add(row);
                    var before = state.Measured;
                    if (card is not null && CardCertificate.Shown(r.Detail) is { } shown) card = CardCertificate.After(card, card.At, shown, null, row.AtUtc);
                    CheckService.Apply(state, row, card?.Offered is null ? check.Confirm : 1);
                    if (CheckService.Judge(alarm, state, before, row, silent) is { } raised) db.CheckAlarms.Add(alarm = raised);
                    else if (alarm?.EndedUtc is not null) alarm = null;
                }
                db.CheckStates.Add(state);
                if (card is not null) db.CheckMemories.Add(new() { CheckId = check.Id, DeviceId = id, Json = card.Write() });
                if (alarm is null) continue;
                // Ein wiederkehrender Fall: schon dreimal vorher ausgefallen und wieder in Ordnung.
                if (check.Name == "Etikettendrucker Halle 2")
                    foreach (var days in new[] { 24, 16, 7 }) db.CheckAlarms.Add(new() { CheckId = check.Id, DeviceId = id, Status = alarm.Status, StartedUtc = w.Now.AddDays(-days), EndedUtc = w.Now.AddDays(-days).AddHours(3) });
                if (check.Name == "Etikettendrucker Halle 2") (alarm.HandledUtc, alarm.HandledBy, alarm.HandledNote) = (w.Now.AddHours(-4), w.Admin.DisplayName, "Netzteil defekt, Ersatz ist bestellt");
                else if (check.Name == "Kasse im Restaurant") (alarm.HandledUtc, alarm.HandledBy, alarm.HandledNote, alarm.SnoozeUntilUtc) = (w.Now.AddHours(-3), w.Admin.DisplayName, "Restaurant hat bis übermorgen Ruhetag", w.Now.AddDays(2));
            }
        }
        // Was auf den messenden Geräten installiert ist, damit die Einstellungen zu den Sensoren es zeigen (ab 0.78.0).
        foreach (var (id, used) in await checks.SensorsAsync(db, default))
            db.DeviceSensors.AddRange(used.Select(sensors.Find).OfType<SensorManifest>().Where(m => !m.Server).Select(m => new DeviceSensorEntity { AgentId = id, Sensor = m.Id, Version = m.Version, AtUtc = w.Now.AddDays(-3) }));
        // Ein Gerät, das neue Fassungen nicht einzeln nachladen kann (ab 0.88.0).
        if (w.Machines.FirstOrDefault(m => m.Name == "DO-WEB-01") is { } full && db.DeviceSensors.Local.FirstOrDefault(s => s.AgentId == full.Id && s.Sensor == ping.Id) is { } old)
            (old.Version, old.Note) = ("0.9.0", "Misst mit der eingebauten Version 0.9.0. Die neue ließ sich nicht nachladen: Es sind nur 6 MB Speicherplatz frei, nötig sind 20 MB. Sie kommt mit einem Agent-Update.");
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        db.ChangeTracker.AutoDetectChangesEnabled = true;
    }

    private static DateTimeOffset Cut(DateTimeOffset at) => new(at.Ticks - at.Ticks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);

    /// <summary>Fällige Checks der laufenden Geräte. Neue kommen so nach höchstens einer halben Minute dran.</summary>
    public static async Task TickAsync(IServiceProvider services, IReadOnlyCollection<Guid> online, DateTimeOffset now, CancellationToken ct)
    {
        var (db, checks) = (services.GetRequiredService<BastionDbContext>(), services.GetRequiredService<CheckService>());
        var last = (await db.CheckStates.AsNoTracking().Select(s => new { s.CheckId, s.DeviceId, s.AtUtc }).ToListAsync(ct)).ToDictionary(s => (s.CheckId, s.DeviceId), s => s.AtUtc);
        List<(Guid, CheckDto)> live = [];
        foreach (var (id, list) in await checks.ForAsync(db, db.Agents.Where(a => online.Contains(a.Id)), ct))
        {
            live.AddRange(list.Where(c => c.Runs && c.Check.Live).Select(c => (id, checks.Describe(c.Check))));
            var due = list.Where(c => c.Runs && Simulated(c.Check) && !(last.TryGetValue((c.Check.Id, id), out var at) && at.AddSeconds(c.Check.IntervalSeconds) > now)).Select(c => Measure(checks.Sensors, checks.Describe(c.Check), id, now, manual: false)).ToList();
            if (due.Count > 0) await checks.StoreAsync(id, due, ct);
        }
        foreach (var n in (await checks.ForNetworkAsync(db, db.NetworkDevices.Where(d => d.MonitorId != null && online.Contains(d.MonitorId.Value)), ct)).Values)
            if (n.Monitor is { } monitor && n.Checks.Where(c => c.Runs && Simulated(c.Check) && !(last.TryGetValue((c.Check.Id, n.Device), out var at) && at.AddSeconds(c.Check.IntervalSeconds) > now)).Select(c => Measure(checks.Sensors, checks.Describe(c.Check), monitor, now, manual: false)).ToList() is { Count: > 0 } due)
                await checks.StoreAsync(monitor, due, ct);
        _live = live;
    }

    /// <summary>Alles andere misst Bastion auch in der Demo selbst, aus den gespeicherten Daten.</summary>
    private static bool Simulated(CheckEntity c) => c.Sensor is "ping" or "line" or "certificate" or "hardware";

    /// <summary>Was das Gerät gemessen hätte. Zum selben Zeitpunkt kommt immer dasselbe heraus.</summary>
    public static CheckResultDto Measure(SensorCatalog sensors, CheckDto check, Guid agent, DateTimeOffset at, bool manual)
    {
        var address = check.Settings.GetValueOrDefault("address") ?? "";
        if (check.Sensor == "hardware") return Hardware(sensors, check, at, manual);
        if (check.Sensor != "ping")
        {
            var beat = new Random(HashCode.Combine(Stable(agent.ToString()), at.ToUnixTimeSeconds() / 60));
            var (delay, jitter, days) = (Math.Round(11 + beat.NextDouble() * 5, 1), Math.Round(.8 + beat.NextDouble() * 2, 1), 63);
            var known = check.Sensor == "line"
                ? new SensorReading($"Ø {delay.ToString("0.0", Numbers)} ms, Schwankung {jitter.ToString("0.0", Numbers)} ms, Verlust 0 %", new Dictionary<string, double> { ["avg"] = delay, ["jitter"] = jitter, ["loss"] = 0 })
                : new SensorReading($"Gültig bis {at.AddDays(days):dd.MM.yyyy}, noch {days} Tage", new Dictionary<string, double> { ["days"] = days });
            return new(check.Id, at, sensors.Find(check.Sensor) is { } s ? (int)SensorRules.Rate(s, check.Limits, known) : 0, known.Message, known.Values, 900, manual);
        }
        var random = new Random(HashCode.Combine(Stable(address), Stable(agent.ToString()), at.ToUnixTimeSeconds() / (check.LiveSeconds ?? 60)));
        var count = check.Settings.TryGetValue("count", out var text) && int.TryParse(text, out var n) ? n : 4;
        var hour = at.Hour + at.Minute / 60.0;
        // Tagsüber ist auf den Leitungen mehr los.
        var busy = 1 + .5 * Math.Max(0, Math.Sin((hour - 6) / 12 * Math.PI));
        var (middle, spread, lost) = address switch
        {
            _ when DemoNetworkDevices.Down(address) => (0, 0, 1.0),
            _ when address.StartsWith("drucker", StringComparison.OrdinalIgnoreCase) => (2.1, .8, at > PrinterOff ? 1.0 : 0),
            _ when address.StartsWith("leitung", StringComparison.OrdinalIgnoreCase) => (12 * busy, 9, 0.0),
            _ when address.StartsWith("vpn", StringComparison.OrdinalIgnoreCase) => (random.NextDouble() < .005 ? 340 : 158 * busy, 40.0, random.NextDouble() < .004 ? .5 : 0),
            _ when address.EndsWith(".example.net", StringComparison.OrdinalIgnoreCase) || address.StartsWith("10.", StringComparison.Ordinal) => (.7, .5, 0.0),
            _ => (13 * busy, 7.0, random.NextDouble() < .012 ? 1.0 : 0),
        };
        var times = Enumerable.Range(0, count).Where(_ => random.NextDouble() >= lost).Select(_ => Math.Round(Math.Max(.2, middle + (random.NextDouble() - .35) * spread), 1)).ToList();
        var reading = times.Count == 0
            ? new SensorReading($"Keine Antwort von {address}", new Dictionary<string, double> { ["loss"] = 100 }, SensorStatus.Error)
            : new SensorReading($"{times.Count}/{count} Antworten, Ø {times.Average().ToString("0.0", Numbers)} ms", new Dictionary<string, double> { ["avg"] = Math.Round(times.Average(), 2), ["max"] = times.Max(), ["min"] = times.Min(), ["loss"] = Math.Round(100.0 * (count - times.Count) / count, 1) });
        var status = sensors.Find(check.Sensor) is { } sensor ? SensorRules.Rate(sensor, check.Limits, reading) : reading.Status;
        return new(check.Id, at, (int)status, reading.Message, reading.Values, (int)(250 * (count - 1) + times.Sum() + (count - times.Count) * 1000), manual);
    }

    /// <summary>Die Karte im Hotel hat seit einem Firmware-Update ein neues Zertifikat.</summary>
    private static readonly DateTimeOffset NewCertificate = DateTimeOffset.UtcNow.AddHours(-5);
    private static string Certificate(string address, bool renewed = false) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(renewed ? address + "#2" : address)));

    /// <summary>Eine Fernwartungskarte. Der Hersteller steckt im Namen der Karte.</summary>
    private static CheckResultDto Hardware(SensorCatalog sensors, CheckDto check, DateTimeOffset at, bool manual)
    {
        var address = check.Settings.GetValueOrDefault("address") ?? "";
        var random = new Random(HashCode.Combine(Stable(address), at.ToUnixTimeSeconds() / 60));
        var certificate = Certificate(address, address.StartsWith("irmc", StringComparison.Ordinal) && at > NewCertificate);
        if (CardCertificate.Fixed(check.Settings) is { } wanted && CardCertificate.Clean(wanted) != certificate)
            return new(check.Id, at, (int)SensorStatus.Warning, "Die Karte zeigt ein anderes Zertifikat als bisher. Bastion meldet sich erst wieder an, wenn es im Check bestätigt ist.", new Dictionary<string, double>(), 180 + random.Next(120), manual, $"{CheckParts.Start}\nZertifikat: {certificate}\n{CheckParts.End}");
        var worn = address.StartsWith("idrac", StringComparison.Ordinal) && at > DateTimeOffset.UtcNow.AddDays(-2);
        // Nachmittags wird es im Serverraum etwas wärmer.
        var inlet = Math.Round(21.5 + 1.5 * Math.Sin((at.Hour + at.Minute / 60.0 - 9) / 12 * Math.PI) + random.NextDouble() * .6, 0);
        var watts = Math.Round(168 + 40 * Math.Max(0, Math.Sin((at.Hour - 6) / 12.0 * Math.PI)) + random.NextDouble() * 12, 0);
        var (first, second) = (Math.Round(watts * .52), Math.Round(watts * .48));
        var (maker, model, serial, bios, card) = address switch
        {
            _ when address.StartsWith("ilo", StringComparison.Ordinal) => ("HPE", "ProLiant DL380 Gen10", "CZJ0000DEMO", "U30 v2.90", "iLO 5 v2.99"),
            _ when address.StartsWith("idrac", StringComparison.Ordinal) => ("Dell", "PowerEdge R640", "DEMO123", "2.19.1", "iDRAC 7.00.00.171"),
            _ => ("Fujitsu", "PRIMERGY RX2530 M5", "YMDEMO0001", "V5.0.0.14", "iRMC S5 3.37P"),
        };
        // Name, Größe, Restlebensdauer, Modell und Seriennummer der Laufwerke.
        (string Name, int Size, int Life, string Model, string Serial)[] drives = maker switch
        {
            "HPE" => [("Slot 0 Port 1I Box 1 Bay 1", 960, 94, "960GB 6G SATA SSD", "S5DEMO000001"), ("Slot 0 Port 1I Box 1 Bay 2", 960, 95, "960GB 6G SATA SSD", "S5DEMO000002"),
                ("Slot 0 Port 1I Box 1 Bay 3", 1920, 97, "1920GB 12G SAS SSD", "S5DEMO000003"), ("Slot 0 Port 1I Box 1 Bay 4", 1920, 97, "1920GB 12G SAS SSD", "S5DEMO000004")],
            "Dell" => [("Solid State Disk 0:1:0", 960, 71, "MZ7KH960DEMO", "S47DEMO00001"), ("Solid State Disk 0:1:1", 960, 38, "MZ7KH960DEMO", "S47DEMO00002")],
            _ => [("Drive 0", 480, 88, "MTFDDAK480DEMO", "DEMO18210001"), ("Drive 1", 480, 88, "MTFDDAK480DEMO", "DEMO18210002")],
        };
        var life = drives.Min(d => d.Life);
        var fans = Enumerable.Range(1, 6).Select(i => (Name: $"Fan {i}", Speed: 24 + random.Next(3))).ToList();
        List<string> list = [CheckParts.Start, $"Zertifikat: {certificate}"];
        void Area(string title, IEnumerable<string> rows) { list.Add("#" + title); list.AddRange(rows); }
        Area("Server", [$"info\tModell\t{maker} {model}", $"info\tSeriennummer\t{serial}", $"info\tBIOS\t{bios}", $"info\tFernwartungskarte\t{card}", "info\tAbfrage über\tRedfish"]);
        Area("Messwerte", [$"ok\tZuluft\t{inlet} °C", $"ok\tVerbrauch\t{watts} W"]);
        Area("Netzteile", [$"ok\tPSU 1\t{first} W", $"ok\tPSU 2\t{second} W"]);
        Area("Lüfter", fans.Select(f => $"ok\t{f.Name}\t{f.Speed} %"));
        Area("Temperaturen", [$"ok\tInlet\t{inlet} °C", $"ok\tCPU 1\t{44 + random.Next(6)} °C", $"ok\tCPU 2\t{43 + random.Next(6)} °C"]);
        Area("RAID-Verbünde", drives.Chunk(2).Select((pair, i) => $"ok\t{(i == 0 ? "System" : "Daten")}\tRAID 1, {pair[0].Size} GB"));
        Area("Laufwerke", drives.Select(d => worn && d.Life == life ? $"warn\t{d.Name}\t{d.Size} GB, Restlebensdauer {d.Life} %\tAusfall angekündigt\t{d.Model} · Seriennummer {d.Serial}" : $"ok\t{d.Name}\t{d.Size} GB, Restlebensdauer {d.Life} %\t\t{d.Model} · Seriennummer {d.Serial}"));
        Area("Arbeitsspeicher", Enumerable.Range(1, 4).Select(i => $"ok\tPROC {(i + 1) / 2} DIMM {i}\t32 GB"));
        Area("Prozessoren", Enumerable.Range(1, 2).Select(i => $"ok\tProc {i}\tIntel(R) Xeon(R) Silver 4210 CPU @ 2.20GHz"));
        list.Add(CheckParts.End);
        var values = new Dictionary<string, double> { ["inlet"] = inlet, ["power"] = watts, ["fan"] = fans.Max(f => f.Speed), ["life"] = life, ["faults"] = worn ? 1 : 0, ["log"] = 0 };
        var reading = new SensorReading(worn ? $"Laufwerk {drives[^1].Name}: Ausfall angekündigt" : $"Alles in Ordnung · Zuluft {inlet} °C · {watts} W", values, worn ? SensorStatus.Warning : SensorStatus.Ok);
        return new(check.Id, at, (int)(sensors.Find(check.Sensor) is { } s ? SensorRules.Rate(s, check.Limits, reading) : reading.Status), reading.Message, values, 2400 + random.Next(1500), manual, string.Join('\n', list));
    }

    /// <summary>Checks im Live-Betrieb: Gerät, das misst, und was es misst.</summary>
    private static volatile IReadOnlyList<(Guid Agent, CheckDto Check)> _live = [];
    public static readonly TimeSpan LiveBeat = TimeSpan.FromSeconds(5);

    public static void ShowLive(IServiceProvider services, DateTimeOffset now)
    {
        var (checks, sensors) = (services.GetRequiredService<CheckService>(), services.GetRequiredService<SensorCatalog>());
        foreach (var (agent, check) in _live)
            // Beim ersten Mal gleich die letzten Minuten, sonst wäre das Diagramm nach dem Start leer.
            for (var i = checks.Recent(check.Id, agent).Count == 0 ? (int)(CheckService.LiveSpan / LiveBeat) - 1 : 0; i >= 0; i--) checks.Show(agent, Measure(sensors, check, agent, now - i * LiveBeat, manual: false));
    }

    private static int Stable(string text) => text.Aggregate(17, (h, c) => unchecked(h * 31 + c));
}
