using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Backups;
using Bastion.Server.Certificates;
using Bastion.Server.Checks;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Languages;
using Bastion.Server.Library;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Customers;
using Bastion.Server.Users;
using Bastion.Server.Workflows;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Notifications;

/// <summary>
/// Meldet Alarme und Ereignisse nach den Regeln (ab 0.112.0). Bastion vergleicht dafür alle paar Sekunden den Stand der Datenbank mit dem, was schon gemeldet ist:
/// So geht bei einem Neustart nichts verloren und nichts kommt doppelt.
/// </summary>
public sealed class NotifyWatch(IServiceScopeFactory scopes, Notifier notifier, AgentConnectionTracker tracker, OfflineSettings offline, CertificateBoard certificates, DemoMode demo, IOptions<BastionOptions> options, TimeProvider time, ILogger<NotifyWatch> logger) : BackgroundService
{
    public const int KeepDays = 90;
    /// <summary>So viel vom Text eines Benutzers steht in der Nachricht.</summary>
    private const int MaxReport = 1500;
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(10), Overlap = TimeSpan.FromMinutes(1), Slow = TimeSpan.FromMinutes(5);
    /// <summary>Nach einem Neustart von Bastion verbinden sich erst alle Geräte wieder.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMinutes(4);
    /// <summary>Abstand zum nächsten Versuch. Danach gilt die Nachricht als gescheitert.</summary>
    internal static readonly int[] Retries = [1, 5, 15, 60, 240];
    /// <summary>Ab diesem Fehlschlag springt der Ersatzkanal ein.</summary>
    private const int SpareFrom = 2;
    private static readonly Dictionary<string, string> Recorded = new() { [NotifyEvents.Job] = WorkflowCatalog.Job, [NotifyEvents.Update] = WorkflowCatalog.UpdateFail, [NotifyEvents.Vulnerability] = WorkflowCatalog.Vuln };

    private sealed record Cursor(DateTimeOffset At, Dictionary<string, DateTimeOffset> Seen);
    /// <summary>VMs, die beim letzten Blick gesichert waren.</summary>
    private HashSet<string> _saved = [];
    private sealed record First(DateTimeOffset At, short Level);
    private sealed record Found(string Event, string Key, Guid Device, short Level, string Title, string Detail, DateTimeOffset At);
    private sealed record Place(string Name, bool Network, Guid? SiteId, string Site, Guid? CustomerId, string Customer, IReadOnlyList<string> CustomerTags, NotifyMember Member, bool Cloud = false);
    private sealed record Look(List<NotifyIncident> Incidents, IReadOnlyDictionary<Guid, NotifySite> Ended, List<NotifyContact> Contacts, HashSet<Guid> Maintained);

    private (DateTimeOffset At, string Heard, List<Found> List)? _slow;
    private DateTimeOffset _pruned;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (demo.Enabled) return;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(20), time, ct);
            using var timer = new PeriodicTimer(Every, time);
            do
            {
                try { await PassAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Benachrichtigungen: Regeln nicht geprüft"); }
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) { }
    }

    internal async Task PassAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        Texts.Current = Texts.Plain;
        var at = time.GetUtcNow();
        var marks = await db.NotifyMarks.ToDictionaryAsync(m => m.Key, ct);
        await SecretAsync(db, marks, at, ct);
        if (at - _pruned > TimeSpan.FromHours(1))
        {
            _pruned = at;
            await db.NotifyDeliveries.Where(d => d.ClosedUtc != null && d.CreatedUtc < at.AddDays(-KeepDays)).ExecuteDeleteAsync(ct);
        }
        var rules = (await db.NotifyRules.AsNoTracking().OrderBy(r => r.Order).ToListAsync(ct)).ConvertAll(r => (Entity: r, Rule: NotifyRule.Parse(r.SettingsJson)));
        var active = rules.Where(r => r.Entity.Enabled).ToList();
        var open = await db.NotifyDeliveries.Where(d => d.ClosedUtc == null && d.RuleId != null).ToListAsync(ct);
        var timing = await NotifyTiming.LoadAsync(db, ct);
        if (active.Count > 0 || open.Count > 0)
        {
            var look = await LookAsync(scope.ServiceProvider, db, active, timing, marks, at, ct);
            var customers = active.Exists(r => r.Rule.Contact) ? await db.CustomerContacts.AsNoTracking().Where(c => c.IsPrimary && c.Email != "").Select(c => new { c.CustomerId, c.Email }).ToListAsync(ct) : [];
            var now = new NotifyNow(at, timing, timing.QuietUntil(at, TimeZoneInfo.Local), customers.GroupBy(c => c.CustomerId).ToDictionary(g => g.Key, g => g.First().Email));
            var wait = at.AddMinutes(-active.Select(r => r.Rule.Wait).DefaultIfEmpty(0).Max());
            var last = (await db.NotifyDeliveries.AsNoTracking().Where(d => d.SentUtc > wait && d.RuleId != null && d.Kind != NotifyDeliveryEntity.End).Select(d => new { Rule = d.RuleId!.Value, d.Source, d.SentUtc, d.Level }).ToListAsync(ct))
                .GroupBy(d => (d.Rule, d.Source)).ToDictionary(g => g.Key, g => (g.Max(d => d.SentUtc!.Value), g.MaxBy(d => d.SentUtc)!.Level));
            var over = await OverAsync(db, open, active, look, timing, at, ct);
            var made = NotifyPlan.Next(now, active, look.Incidents, open, last, over);
            db.NotifyDeliveries.AddRange(made);
            await db.SaveChangesAsync(ct);
        }
        await SendAsync(db, rules.ToDictionary(r => r.Entity.Id, r => r.Rule), new(at, timing, timing.QuietUntil(at, TimeZoneInfo.Local), new Dictionary<Guid, string>()), ct);
        await db.SaveChangesAsync(ct);
    }

    private static T? Read<T>(Dictionary<string, NotifyMarkEntity> marks, string key) where T : class { try { return marks.TryGetValue(key, out var m) ? JsonSerializer.Deserialize<T>(m.Json) : null; } catch (JsonException) { return null; } }

    private static void Write(BastionDbContext db, Dictionary<string, NotifyMarkEntity> marks, string key, object? value)
    {
        if (value is null) { if (marks.Remove(key, out var gone)) db.NotifyMarks.Remove(gone); return; }
        var json = JsonSerializer.Serialize(value);
        if (!marks.TryGetValue(key, out var m)) db.NotifyMarks.Add(marks[key] = m = new() { Key = key });
        if (m.Json != json) m.Json = json;
    }

    private static bool Hears(IEnumerable<(NotifyRuleEntity Entity, NotifyRule Rule)> rules, string kind) => rules.Any(r => r.Rule.Send && (r.Rule.Events.Count + r.Rule.Sensors.Count == 0 || r.Rule.Events.Contains(kind)));

    // ---- Was ist los ----

    private async Task<Look> LookAsync(IServiceProvider services, BastionDbContext db, List<(NotifyRuleEntity Entity, NotifyRule Rule)> rules, NotifyTiming timing, Dictionary<string, NotifyMarkEntity> marks, DateTimeOffset now, CancellationToken ct)
    {
        var maintained = await CheckService.MaintainedAsync(db, null, now, ct);
        var setup = await Customers.Commissioning.DevicesAsync(db, null, ct);

        // Standorte
        var agents = await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null && a.SiteId != null).Select(a => new { a.Id, Site = a.SiteId!.Value, a.Hostname, a.OsPlatform, a.DeviceType, a.DeviceTypeOverride, a.OfflineMonitoring, a.LastSeenUtc, a.ShutdownKind, a.ShutdownUtc }).ToListAsync(ct);
        var contacts = agents.Where(a => !setup.Contains(a.Id)).Select(a =>
        {
            var agent = new AgentEntity { Id = a.Id, Hostname = a.Hostname, OsPlatform = a.OsPlatform, DeviceType = a.DeviceType, DeviceTypeOverride = a.DeviceTypeOverride, OfflineMonitoring = a.OfflineMonitoring, LastSeenUtc = a.LastSeenUtc, ShutdownKind = a.ShutdownKind, ShutdownUtc = a.ShutdownUtc };
            var online = tracker.IsConnected(a.Id);
            return new NotifyContact(a.Id, a.Site, a.Hostname, online, agent.Watched, DeviceState.For(agent, online, false, now, offline.Current).Key == "offline", a.LastSeenUtc);
        }).ToList();
        var known = Read<Dictionary<Guid, NotifySite>>(marks, "sites") ?? [];
        var sites = now - offline.Current.ServerStart < Settle ? known : NotifySite.Next(known, contacts, timing, now, offline.Current.WarnAfter);
        Write(db, marks, "sites", sites.Count == 0 ? null : sites);
        var ended = known.Where(s => s.Value.Sure && !sites.ContainsKey(s.Key)).ToDictionary();

        // Alarme
        var alarms = await db.CheckAlarms.AsNoTracking().Where(a => a.EndedUtc == null).ToListAsync(ct);
        var checkIds = alarms.Where(a => a.CheckId is not null).Select(a => a.CheckId!.Value).Distinct().ToList();
        var checks = await db.Checks.AsNoTracking().Where(c => checkIds.Contains(c.Id)).Select(c => new { c.Id, c.Name, c.Sensor, Json = c.Sensor == ScriptChecks.SensorId ? c.SettingsJson : null }).ToDictionaryAsync(c => c.Id, ct);
        var states = (await db.CheckStates.AsNoTracking().Where(s => checkIds.Contains(s.CheckId)).Select(s => new { s.CheckId, s.DeviceId, s.Message }).ToListAsync(ct)).ToDictionary(s => (s.CheckId, s.DeviceId), s => s.Message);

        var slow = await SlowAsync(services, db, rules, marks, now, ct);
        var once = await OnceAsync(db, rules, marks, now, ct);

        var ids = alarms.Select(a => a.DeviceId).Concat(slow.Select(f => f.Device)).Concat(once.Select(f => f.Device)).Concat(sites.Where(s => s.Value.Sure).SelectMany(s => s.Value.Devices)).ToHashSet();
        var places = await PlacesAsync(db, ids, ct);
        List<NotifyIncident> list = [];
        NotifyIncident? At(string kind, string key, string source, short level, string title, string detail, DateTimeOffset since, bool lasting, Guid device)
        {
            if (setup.Contains(device) || !places.TryGetValue(device, out var p)) return null;
            return new(kind, NotifyPlan.Key(key), NotifyPlan.Key(source), level, title, detail, since, lasting)
            {
                DeviceId = device, Network = p.Network, Cloud = p.Cloud, Device = p.Name, SiteId = p.SiteId, Site = p.Site, CustomerId = p.CustomerId, Customer = p.Customer, CustomerTags = p.CustomerTags, Members = [p.Member], Maintained = maintained.Contains(device),
                Behind = kind is NotifyEvents.Offline or NotifyEvents.Check && p.SiteId is { } site && sites.TryGetValue(site, out var lost) && since >= lost.From ? SiteKey(site) : null,
            };
        }
        foreach (var a in alarms)
        {
            var level = (short)(a.Status == (short)Bastion.Sensors.SensorStatus.Error ? 2 : 1);
            if (a.CheckId is not { } id)
            {
                if (At(NotifyEvents.Offline, $"alarm:{a.Id}", $"offline:{a.DeviceId:N}", level, "Gerät offline", "", a.StartedUtc, true, a.DeviceId) is { } lost) list.Add(lost with { Handled = a.Handled(now), RemindFrom = 1 });
            }
            else if (checks.TryGetValue(id, out var c) && At(NotifyEvents.Check, $"alarm:{a.Id}", $"check:{id:N}:{a.DeviceId:N}", level, c.Name, states.GetValueOrDefault((id, a.DeviceId)) ?? "", a.StartedUtc, true, a.DeviceId) is { } found)
                list.Add(found with { Check = c.Name, Sensor = c.Sensor, Script = c.Json is { } json && Guid.TryParse(CheckEntity.Read<string>(json).GetValueOrDefault(ScriptChecks.ScriptField), out var script) ? script : null, Handled = a.Handled(now), RemindFrom = 1 });
        }
        foreach (var f in slow) if (At(f.Event, f.Key, f.Key, f.Level, f.Title, f.Detail, f.At, true, f.Device) is { } i) list.Add(i with { RemindFrom = f.Event == NotifyEvents.Backup ? 24 : 0 });
        // Gehört zu keinem Gerät und keinem Kunden.
        if (services.GetService<Users.AuditChain>()?.Report is { Broken: true } report && Hears(rules, NotifyEvents.Activity))
        {
            var key = NotifyPlan.Key($"activity:{report.Problems[0].Key}");
            list.Add(new(NotifyEvents.Activity, key, key, 2, "Activity Feed verändert", string.Join('\n', report.Problems.Take(Math.Min(report.Fresh, 5)).Select(p => p.Text)), report.At, true));
        }
        if (Hears(rules, NotifyEvents.Certificate) && services.GetService<Tls.ServerCertificates>() is { } own) list.AddRange(own.Due());
        if (Hears(rules, NotifyEvents.Credential)) list.AddRange(await Credentials.CredentialExpiry.DueAsync(db, now, ct));
        foreach (var f in once) if (At(f.Event, f.Key, f.Key, f.Level, f.Title, f.Detail, f.At, false, f.Device) is { } i) list.Add(i);
        foreach (var (id, s) in sites.Where(s => s.Value.Sure))
        {
            var devices = s.Devices.Select(d => places.GetValueOrDefault(d)).OfType<Place>().ToList();
            if (devices.Count == 0) continue;
            var p = devices[0];
            list.Add(new(NotifyEvents.Site, SiteKey(id), SiteKey(id), 2, "Standort nicht erreichbar", $"Alle {s.Devices.Count} überwachten Geräte sind seit {TimeZoneInfo.ConvertTime(s.At, TimeZoneInfo.Local):HH\\:mm} Uhr weg.\nVermutlich Internet oder Strom. Einzelne Geräte meldet Bastion erst wieder, wenn der Standort zurück ist.", s.At, true)
            {
                SiteId = id, Site = p.Site, CustomerId = p.CustomerId, Customer = p.Customer, CustomerTags = p.CustomerTags, Members = devices.ConvertAll(d => d.Member), Maintained = s.Devices.TrueForAll(maintained.Contains), RemindFrom = 1,
                Handled = alarms.Exists(a => a.CheckId is null && s.Devices.Contains(a.DeviceId)) && alarms.Where(a => a.CheckId is null && s.Devices.Contains(a.DeviceId)).All(a => a.Handled(now)),
            });
        }
        return new(list, ended, contacts, maintained);
    }

    private static string SiteKey(Guid site) => $"site:{site:N}";

    private static async Task<Dictionary<Guid, Place>> PlacesAsync(BastionDbContext db, HashSet<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var own = await db.Agents.AsNoTracking().Where(a => ids.Contains(a.Id) && a.RemovalRequestedUtc == null)
            .Select(a => new { a.Id, a.Hostname, a.OsPlatform, a.DeviceType, a.DeviceTypeOverride, Health = a.OsPlatform == "linux" && a.DeviceTypeOverride == null ? a.HealthJson : null, a.Tags, a.SiteId, Site = a.Site!.Name, SiteTags = a.Site.InheritedTags, Customer = (Guid?)a.Site.CustomerId, CustomerName = a.Site.Customer!.Name, CustomerTags = a.Site.Customer.InheritedTags, Own = a.Site.Customer.Tags }).ToListAsync(ct);
        var result = own.ToDictionary(a => a.Id, a => new Place(a.Hostname, false, a.SiteId, a.Site ?? "", a.Customer, a.CustomerName ?? "", TagInheritance.Join(a.CustomerTags, a.Own),
            new(AgentEntity.TypeOf(a.OsPlatform, a.DeviceType, a.DeviceTypeOverride) switch { "Server" => NotifyRule.Server, NetworkDeviceKinds.AgentClass => NotifyRule.Network, _ => NotifyRule.Workstation }, TagInheritance.Join(a.Tags, a.SiteTags, a.CustomerTags), NotifyRule.SystemOf(a.OsPlatform, a.DeviceType, a.DeviceTypeOverride, a.Health is not null && HealthStore.Parse(a.Health)?.Desktop == true))));
        if (result.Count == ids.Count) return result;
        foreach (var d in await db.NetworkDevices.AsNoTracking().Where(d => ids.Contains(d.Id)).Select(d => new { d.Id, d.Name, d.Tags, d.SiteId, Site = d.Site!.Name, SiteTags = d.Site.InheritedTags, d.CustomerId, CustomerName = d.Customer!.Name, CustomerTags = d.Customer.InheritedTags, Own = d.Customer.Tags }).ToListAsync(ct))
            result[d.Id] = new(d.Name, true, d.SiteId, d.Site ?? "", d.CustomerId, d.CustomerName ?? "", TagInheritance.Join(d.CustomerTags, d.Own), new(NotifyRule.Network, TagInheritance.Join(d.Tags, d.SiteTags, d.CustomerTags)));
        if (result.Count == ids.Count) return result;
        foreach (var t in await db.M365Tenants.AsNoTracking().Where(t => ids.Contains(t.Id)).Select(t => new { t.Id, t.Name, t.CustomerId, CustomerName = t.Customer!.Name, CustomerTags = t.Customer.InheritedTags, Own = t.Customer.Tags }).ToListAsync(ct))
            result[t.Id] = new(t.Name, false, null, "", t.CustomerId, t.CustomerName ?? "", TagInheritance.Join(t.CustomerTags, t.Own), new(NotifyRule.Cloud, t.CustomerTags), true);
        return result;
    }

    /// <summary>Sicherungen und Zertifikate. Beides ändert sich selten und ist viel zu lesen.</summary>
    private async Task<List<Found>> SlowAsync(IServiceProvider services, BastionDbContext db, List<(NotifyRuleEntity Entity, NotifyRule Rule)> rules, Dictionary<string, NotifyMarkEntity> marks, DateTimeOffset now, CancellationToken ct)
    {
        var (backup, cert, wanted) = (Hears(rules, NotifyEvents.Backup), Hears(rules, NotifyEvents.Certificate), Hears(rules, NotifyEvents.Baseline));
        var vms = Hears(rules, NotifyEvents.VmBackup);
        var heard = $"{backup} {cert} {wanted} {vms}";
        if (_slow is { } fresh && fresh.Heard == heard && now - fresh.At < Slow) return fresh.List;
        List<Found> list = [];
        if (backup)
        {
            var ms = now.ToUnixTimeMilliseconds();
            foreach (var device in await services.GetRequiredService<BackupBook>().LoadAsync(db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null), ct))
                // Läuft der Auftrag gerade noch einmal, ist er noch nicht wieder in Ordnung.
                foreach (var j in device.Data.Jobs.Select(j => BackupReading.At(j, ms)).Where(j => j.State == "bad" || j is { Running: true, Result: "bad" }).DistinctBy(j => (j.Product, j.Title)))
                    list.Add(new(NotifyEvents.Backup, $"backup:{device.Id:N}:{j.Product}:{j.Title}", device.Id, 2, "Sicherung fehlgeschlagen", string.Join('\n', new[] { $"Auftrag: {j.Title} ({j.Product})", j.Why }.Where(x => !string.IsNullOrWhiteSpace(x))), now));
        }
        if (cert)
            foreach (var c in (await certificates.RowsAsync(db, new EffectiveAccess([(Permissions.FullAccess, null)]), null, ct)).Where(c => c.Trouble))
                list.Add(new(NotifyEvents.Certificate, $"cert:{c.Id}", c.Agent, (short)(c.Tone == "bad" ? 2 : 1), c.Days < 0 ? "Zertifikat ist abgelaufen" : c.Days == 0 ? "Zertifikat läuft heute ab" : c.Days == 1 ? "Zertifikat läuft morgen ab" : $"Zertifikat läuft in {c.Days} Tagen ab", c.Subject, now));
        if (wanted)
            foreach (var x in await (from b in db.BaselineStates.AsNoTracking() where b.State == BaselineStateEntity.Differs || b.State == BaselineStateEntity.Failed join v in db.Baselines on b.BaselineId equals v.Id select new { b.AgentId, b.BaselineId, b.Message, v.Name }).ToListAsync(ct))
                list.Add(new(NotifyEvents.Baseline, $"baseline:{x.AgentId:N}:{x.BaselineId:N}", x.AgentId, 1, "Vorgabe weicht ab", $"{x.Name}: {x.Message}", now));
        HashSet<string> saved = [];
        if (vms)
            foreach (var v in await services.GetRequiredService<VmBackups>().LoadAsync(null, ct))
            {
                if (v.State == "ok") saved.Add(NotifyPlan.Key(v.Key));
                // Was aus ist und noch nie gesichert wurde, steht nur auf der Seite „Backups“.
                if (!v.Open || v.State == "none" && !v.Running) continue;
                list.Add(new(NotifyEvents.VmBackup, v.Key, v.HostId, (short)(v.State == "gone" ? 2 : 1), v.State == "gone" ? "VM wird nicht mehr gesichert" : "VM ohne Backup",
                    string.Join('\n', new[] { $"{v.Name} ({v.GuestId.Split('/')[^1]})", v.Why, v.Good is { } last ? $"Zuletzt gesichert: {TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(last), TimeZoneInfo.Local):dd.MM.yyyy HH:mm}" : null }.OfType<string>()), now));
            }
        _saved = saved;
        // Seit wann es so ist, steht nirgends. Was beim ersten Blick schon so war, meldet keine Regel.
        foreach (var (kind, on) in new[] { (NotifyEvents.Backup, backup), (NotifyEvents.Certificate, cert), (NotifyEvents.Baseline, wanted), (NotifyEvents.VmBackup, vms) })
        {
            if (!on) { Write(db, marks, kind, null); continue; }
            var before = Read<Dictionary<string, First>>(marks, kind);
            var next = list.Where(f => f.Event == kind).DistinctBy(f => f.Key).ToDictionary(f => f.Key, f => before is null ? new First(DateTimeOffset.UnixEpoch, f.Level) : before.GetValueOrDefault(f.Key) is { } old && old.Level >= f.Level ? old : new First(now, f.Level));
            Write(db, marks, kind, next);
            list = list.ConvertAll(f => f.Event == kind ? f with { At = next[f.Key].At } : f);
        }
        _slow = (now, heard, list);
        return list;
    }

    /// <summary>Einmalige Ereignisse seit dem letzten Durchgang.</summary>
    private static async Task<List<Found>> OnceAsync(BastionDbContext db, List<(NotifyRuleEntity Entity, NotifyRule Rule)> rules, Dictionary<string, NotifyMarkEntity> marks, DateTimeOffset now, CancellationToken ct)
    {
        List<Found> list = [];
        foreach (var (kind, source) in Recorded)
        {
            if (!Hears(rules, kind)) { Write(db, marks, kind, null); continue; }
            if (Read<Cursor>(marks, kind) is not { } cursor) { Write(db, marks, kind, new Cursor(now, [])); continue; }
            var found = (await WorkflowWatch.RecordedAsync(db, source, cursor.At - Overlap, now, ct)).Where(e => !cursor.Seen.ContainsKey(e.Key)).ToList();
            foreach (var e in found)
            {
                string Value(string name) => e.Values.GetValueOrDefault(name) ?? "";
                if (kind == NotifyEvents.Job && e.Marks.GetValueOrDefault("result") == "failed") list.Add(new(kind, $"job:{e.Key}", e.Device, 1, "Job fehlgeschlagen", string.Join('\n', new[] { Value("Job"), Value("Meldung") }.Where(x => x.Length > 0)), e.At));
                if (kind == NotifyEvents.Update) list.Add(new(kind, $"update:{e.Key}", e.Device, 1, "Update fehlgeschlagen", string.Join('\n', new[] { Value("Name"), Value("Meldung") }.Where(x => x.Length > 0)), e.At));
                if (kind == NotifyEvents.Vulnerability && int.TryParse(e.Marks.GetValueOrDefault("level"), out var level) && level >= 4) list.Add(new(kind, $"vuln:{e.Key}", e.Device, 2, "Neue kritische Schwachstelle", $"{e.Reason}{(Value("Vorher") is { Length: > 0 } version ? $"\nInstalliert: {version}" : "")}", e.At));
            }
            var seen = cursor.Seen.Where(s => s.Value > now - 5 * Overlap).ToDictionary();
            foreach (var e in found) seen[e.Key] = now;
            Write(db, marks, kind, new Cursor(now, seen));
        }
        if (!Hears(rules, NotifyEvents.Report)) Write(db, marks, NotifyEvents.Report, null);
        else if (Read<Cursor>(marks, NotifyEvents.Report) is not { } cursor) Write(db, marks, NotifyEvents.Report, new Cursor(now, []));
        else
        {
            var found = (await ReportsAsync(db, cursor.At - Overlap, ct)).Where(f => !cursor.Seen.ContainsKey(f.Key)).ToList();
            var seen = cursor.Seen.Where(s => s.Value > now - 5 * Overlap).ToDictionary();
            foreach (var f in found) seen[f.Key] = now;
            Write(db, marks, NotifyEvents.Report, new Cursor(now, seen));
            list.AddRange(found);
        }
        if (!Hears(rules, NotifyEvents.Device)) Write(db, marks, NotifyEvents.Device, null);
        else
        {
            var all = await db.Agents.AsNoTracking().Where(a => a.LastInventoryUtc != null && a.RemovalRequestedUtc == null).Select(a => new { a.Id, a.OsDescription }).ToListAsync(ct);
            if (Read<HashSet<Guid>>(marks, NotifyEvents.Device) is { } known) list.AddRange(all.Where(a => !known.Contains(a.Id)).Select(a => new Found(NotifyEvents.Device, $"device:{a.Id:N}", a.Id, 0, "Neues Gerät", a.OsDescription ?? "", now)));
            Write(db, marks, NotifyEvents.Device, all.Select(a => a.Id).Order());
        }
        return list;
    }

    /// <summary>Über „Problem melden“ Geschriebenes. Text und Bild kommen kurz davor als eigene Nachrichten, der angehängte Stand des Geräts bleibt im Chat.</summary>
    private static async Task<List<Found>> ReportsAsync(BastionDbContext db, DateTimeOffset since, CancellationToken ct)
    {
        List<Found> list = [];
        foreach (var r in await db.ChatMessages.AsNoTracking().Where(m => m.AtUtc > since && m.Kind == ChatKinds.Auto && m.Author == Chat.ChatService.FactsAuthor).OrderBy(m => m.Id).Select(m => new { m.Id, m.AtUtc, m.Chat }).Take(200).ToListAsync(ct))
        {
            var from = r.AtUtc.AddMinutes(-2);
            var said = await db.ChatMessages.AsNoTracking().Where(m => m.ChatId == r.Chat!.Id && m.Id < r.Id && m.AtUtc >= from && m.Kind == ChatKinds.User).OrderBy(m => m.Id).Select(m => new { m.Text, File = m.FileId != null, Image = m.FileImage != "" }).ToListAsync(ct);
            var text = string.Join('\n', said.Where(m => !m.File).Select(m => m.Text.Trim()));
            var files = said.Count(m => m.File) switch { 0 => null, 1 => said.Exists(m => m.Image) ? "Mit einem Bild, zu sehen im Chat." : "Mit einer Datei, zu sehen im Chat.", var n => $"Mit {n} Dateien, zu sehen im Chat." };
            list.Add(new(NotifyEvents.Report, $"report:{r.Chat!.Id:N}:{r.Id}", r.Chat.AgentId, 1, "Benutzer meldet ein Problem", string.Join('\n', new[] { Chat.ChatViews.NameOf(r.Chat), text.Length > MaxReport ? text[..MaxReport].TrimEnd() + " …" : text, files }.Where(x => !string.IsNullOrWhiteSpace(x))), r.AtUtc));
        }
        return list;
    }

    // ---- Was ist vorbei ----

    private async Task<Func<NotifyDeliveryEntity, NotifyOver?>> OverAsync(BastionDbContext db, List<NotifyDeliveryEntity> open, List<(NotifyRuleEntity Entity, NotifyRule Rule)> rules, Look look, NotifyTiming timing, DateTimeOffset now, CancellationToken ct)
    {
        var there = look.Incidents.Select(i => i.Key).ToHashSet();
        var gone = open.Where(d => !there.Contains(d.Incident)).ToList();
        var ids = gone.Where(d => d.Incident.StartsWith("alarm:", StringComparison.Ordinal)).Select(d => long.Parse(d.Incident["alarm:".Length..], System.Globalization.CultureInfo.InvariantCulture)).Distinct().ToList();
        var alarms = ids.Count == 0 ? [] : await db.CheckAlarms.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var devices = gone.Select(d => d.DeviceId).OfType<Guid>().ToHashSet();
        var checks = alarms.Values.Select(a => a.CheckId).OfType<Guid>().Distinct().ToList();
        var states = checks.Count == 0 ? [] : (await db.CheckStates.AsNoTracking().Where(s => checks.Contains(s.CheckId) && devices.Contains(s.DeviceId)).Select(s => new { s.CheckId, s.DeviceId, s.Status }).ToListAsync(ct)).ToDictionary(s => (s.CheckId, s.DeviceId), s => s.Status);
        var agents = devices.Count == 0 ? [] : (await db.Agents.AsNoTracking().Where(a => devices.Contains(a.Id) && a.RemovalRequestedUtc == null).Select(a => a.Id).ToListAsync(ct)).ToHashSet();
        var networks = devices.Count == 0 ? [] : await db.NetworkDevices.AsNoTracking().Where(d => devices.Contains(d.Id)).Select(d => new { d.Id, d.Online }).ToDictionaryAsync(d => d.Id, d => d.Online, ct);
        var clouds = devices.Count == 0 ? [] : await db.M365Tenants.AsNoTracking().Where(t => devices.Contains(t.Id)).Select(t => t.Id).ToListAsync(ct);
        var credentials = gone.Exists(d => d.Event == NotifyEvents.Credential) ? (await db.Credentials.AsNoTracking().Select(c => c.Id).ToListAsync(ct)).ConvertAll(Credentials.CredentialExpiry.Key) : [];
        return d =>
        {
            var maintained = d.DeviceId is { } id && look.Maintained.Contains(id);
            var silent = new NotifyOver(true, maintained, "");
            if (d.Event == NotifyEvents.Site)
            {
                if (d.SiteId is not { } site || !timing.Site || !look.Contacts.Exists(c => c.Site == site)) return silent;
                var missing = look.Ended.GetValueOrDefault(site) is { } old ? look.Contacts.Where(c => !c.Connected && old.Devices.Contains(c.Id)).Select(c => c.Name).Order(StringComparer.OrdinalIgnoreCase).ToList() : [];
                return new(false, false, missing.Count == 0 ? "" : missing.Count == 1 ? $"1 Gerät fehlt noch: {missing[0]}" : $"{missing.Count} Geräte fehlen noch: {string.Join(", ", missing.Take(20))}");
            }
            if (d.Event == NotifyEvents.Activity) return Hears(rules, d.Event) ? new(false, false, "") : silent;
            // Gelöscht ist nicht erneuert.
            if (d.Event == NotifyEvents.Credential) return Hears(rules, d.Event) && credentials.Contains(d.Incident) ? new(false, false, "") : silent;
            if (d.DeviceId is not { } device || !agents.Contains(device) && !networks.ContainsKey(device) && !clouds.Contains(device)) return silent;
            // Gelöscht, ausgeblendet oder nicht mehr zu erkennen ist nicht gesichert.
            if (d.Event == NotifyEvents.VmBackup) return Hears(rules, d.Event) && _saved.Contains(d.Incident) ? new(false, maintained, "") : silent;
            if (d.Event is NotifyEvents.Backup or NotifyEvents.Certificate or NotifyEvents.Baseline) return Hears(rules, d.Event) ? new(false, maintained, "") : silent;
            if (!alarms.TryGetValue(long.Parse(d.Incident["alarm:".Length..], System.Globalization.CultureInfo.InvariantCulture), out var alarm) || alarm.EndReason is not null) return silent;
            if (alarm.EndedUtc is not { } ended) return null;
            // Ein ausgeschalteter Check schließt seinen Alarm auch, in Ordnung ist damit nichts.
            if (alarm.CheckId is { } check) return states.TryGetValue((check, device), out var status) && !CheckStateEntity.Problem(status) ? new(false, maintained, "") : silent;
            if (agents.Contains(device) ? tracker.IsConnected(device) : networks[device] == true) return new(false, maintained, "");
            // Kurz da und schon wieder weg: noch abwarten.
            return now - ended < TimeSpan.FromMinutes(10) ? null : silent;
        };
    }

    // ---- Senden ----

    private async Task SendAsync(BastionDbContext db, Dictionary<Guid, NotifyRule> rules, NotifyNow now, CancellationToken ct)
    {
        var waiting = await db.NotifyDeliveries.Where(d => d.State == NotifyDeliveryEntity.Waiting || d.State == NotifyDeliveryEntity.Held).ToListAsync(ct);
        if (waiting.Count == 0) return;
        HashSet<string> broken = [];
        foreach (var message in NotifyPlan.Due(now, waiting))
        {
            var rows = message.Rows;
            var first = rows[0];
            // Ein Kanal, der gerade nicht geht, hält die anderen nicht auf.
            if (broken.Contains(first.Channel)) continue;
            var rule = first.RuleId is { } id ? rules.GetValueOrDefault(id) : null;
            var text = notifier.InDefault(() => NotifyText.Of(message, first.Channel, rule, options.Value.PublicUrl, now.At, notifier.Settings));
            if (first is { Attempts: > 0, Subject: { } subject, Body: { } body }) text = text with { Title = subject, Message = body };
            else
            {
                var batch = rows.Count > 1 ? Guid.NewGuid() : (Guid?)null;
                foreach (var r in rows) (r.Subject, r.Body, r.BatchId) = (text.Title, text.Message, batch);
            }
            var (reference, error) = await notifier.DeliverAsync(first.Channel, first.Recipient, text, ct);
            var attempts = first.Attempts + 1;
            string? via = null;
            if (error is not null)
            {
                broken.Add(first.Channel);
                if (attempts >= SpareFrom) via = await SpareAsync(rule, first, text, ct);
            }
            foreach (var r in rows)
            {
                r.Attempts = attempts;
                r.Error = error;
                if (error is null || via is not null) (r.State, r.SentUtc, r.Reference, r.Via) = (NotifyDeliveryEntity.Sent, time.GetUtcNow(), via is null ? reference : null, via);
                else if (attempts > Retries.Length) r.State = NotifyDeliveryEntity.Failed;
                else (r.State, r.DueUtc) = (NotifyDeliveryEntity.Waiting, time.GetUtcNow().AddMinutes(Retries[attempts - 1]));
            }
            // Gleich speichern: Bricht Bastion hier ab, käme die Nachricht sonst noch einmal.
            await db.SaveChangesAsync(CancellationToken.None);
            if (error is null) logger.LogInformation("Benachrichtigung gesendet: {Rule}, {Channel}, {Count} Meldungen", first.Rule, first.Channel, rows.Count);
            else logger.LogWarning("Benachrichtigung über {Channel} nicht zugestellt, Versuch {Attempt}: {Reason}{Via}", first.Channel, attempts, error, via is null ? "" : $" (Ersatzkanal {via} hat übernommen)");
        }
    }

    /// <returns>Der Kanal, der eingesprungen ist.</returns>
    private async Task<string?> SpareAsync(NotifyRule? rule, NotifyDeliveryEntity d, Notification text, CancellationToken ct)
    {
        var settings = notifier.Settings;
        var (channel, to) = rule is { Fallback.Length: > 0 } ? (rule.Fallback, rule.FallbackTo) : (settings.Fallback, settings.FallbackTo);
        if (channel is "" or NotifyRule.NoFallback || channel == d.Channel && (to.Length == 0 || to == d.Recipient) || !settings.On(channel)) return null;
        var any = false;
        foreach (var target in NotifyChannels.Targets(channel, to)) any |= (await notifier.DeliverAsync(channel, target, text with { ReplyTo = null }, ct)).Error is null;
        return any ? channel : null;
    }

    /// <summary>Erinnert daran, dass der Clientschlüssel für Microsoft 365 abläuft.</summary>
    private async Task SecretAsync(BastionDbContext db, Dictionary<string, NotifyMarkEntity> marks, DateTimeOffset now, CancellationToken ct)
    {
        if (notifier.Settings is not { Graph: true, GraphUntil: { } until }) { Write(db, marks, "secret", null); return; }
        var days = until.DayNumber - DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.Local).DateTime).DayNumber;
        var stage = days switch { > 30 => "", > 7 => "30", > 1 => "7", _ => "1" };
        var mark = $"{until:yyyy-MM-dd} {stage}";
        if (stage.Length == 0 || Read<string>(marks, "secret") == mark) return;
        Write(db, marks, "secret", mark);
        await db.SaveChangesAsync(ct);
        notifier.Send(new("graph-secret", days < 0 ? "Der Clientschlüssel für Microsoft 365 ist abgelaufen" : days == 0 ? "Der Clientschlüssel für Microsoft 365 läuft heute ab" : days == 1 ? "Der Clientschlüssel für Microsoft 365 läuft morgen ab" : $"Der Clientschlüssel für Microsoft 365 läuft in {days} Tagen ab",
            "Leg in Entra ID einen neuen an und trag ihn in Bastion unter Einstellungen, Benachrichtigungen, Kanäle ein. Sonst kommen darüber keine Nachrichten mehr."));
    }
}
