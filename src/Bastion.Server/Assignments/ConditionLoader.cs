using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Backups;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Bastion.Server.Assignments;

/// <summary>Holt zu den Feldern aus <see cref="MoreConditions"/>, was Bastion über die Geräte weiß. Geladen wird nur, wonach eine Bedingung fragt.</summary>
public static class ConditionLoader
{
    private static readonly string[] NeedHealth = ["restart", "updates", "antivirus", "antivirusActive", "antivirusCurrent", "bitlocker"], NeedHardware = ["age", "biosVersion", "monitor", "gateway", "dns", "connection", "vpn", "ip"],
        NeedUsers = ["localAdmin", "userCount"], NeedDrives = ["diskFree", "diskFreePercent", "diskType"];

    /// <summary>Gespeicherte Bereiche des Inventars je Feld.</summary>
    private static readonly Dictionary<string, string[]> Areas = new()
    {
        ["tpm"] = [AgentActions.SystemSecurity], ["secureBoot"] = [AgentActions.SystemSecurity], ["osLanguage"] = [AgentActions.SystemSecurity], ["firewall"] = [AgentActions.SystemSecurity, "sys.macsecurity"], ["bitlocker"] = ["sys.macsecurity"],
        ["battery"] = ["sys.battery"], ["printer"] = [AgentActions.SystemPrinters], ["attached"] = ["sys.attached"], ["openPort"] = [AgentActions.SystemPorts], ["share"] = [AgentActions.SystemShares],
        ["certificate"] = ["sys.certs"], ["lastUsed"] = ["sys.usage"], ["task"] = ["auto.list", "sys.cron"], ["entra"] = ["sys.entra"],
    };

    public static async Task<(Dictionary<Guid, Dictionary<string, Fact>>? More, Dictionary<Guid, Dictionary<string, bool?>>? Holds)> LoadAsync(BastionDbContext db, IQueryable<AgentEntity> agents, ISet<string> fields, CancellationToken ct)
    {
        var wanted = fields.Where(MoreConditions.Has).ToHashSet();
        if (wanted.Count == 0) return (null, null);
        var now = DateTimeOffset.UtcNow;
        bool Any(params string[] some) => some.Any(wanted.Contains);
        var (health, hardware, users, drives, sessions, software) = (Any(NeedHealth), Any(NeedHardware), Any(NeedUsers), Any(NeedDrives), Any("user"), Any("softwareCount"));
        var rows = await agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).Select(a => new AgentEntity
        {
            Id = a.Id, Hostname = a.Hostname, SystemHostname = a.SystemHostname, SiteId = a.SiteId, OsPlatform = a.OsPlatform, OsDescription = a.OsDescription, OsBuild = a.OsBuild, OsDisplayVersion = a.OsDisplayVersion, OsVersion = a.OsVersion, CpuModel = a.CpuModel, CpuCores = a.CpuCores,
            TotalMemoryBytes = a.TotalMemoryBytes, AgentVersion = a.AgentVersion, CreatedUtc = a.CreatedUtc, LastSeenUtc = a.LastSeenUtc, LastInventoryUtc = a.LastInventoryUtc, PublicIp = a.PublicIp, LastRemoteIp = a.LastRemoteIp, Domain = a.Domain, LastUser = a.LastUser,
            BootTimeUtc = a.BootTimeUtc, MaintenanceUntilUtc = a.MaintenanceUntilUtc, IsLaptop = a.IsLaptop, Virtualization = a.Virtualization, Manufacturer = a.Manufacturer, Model = a.Model,
            NetworkJson = hardware ? a.NetworkJson : null, HardwareJson = hardware ? a.HardwareJson : null, HealthJson = health ? a.HealthJson : null, UsersJson = users ? a.UsersJson : null, DrivesJson = drives ? a.DrivesJson : null,
            SessionsJson = sessions ? a.SessionsJson : null, SoftwareJson = software ? a.SoftwareJson : null,
        }).ToListAsync(ct);
        var ids = rows.ConvertAll(r => r.Id);
        var all = rows.ToDictionary(r => r.Id, _ => new Dictionary<string, Fact>());

        var kinds = wanted.SelectMany(f => Areas.GetValueOrDefault(f) ?? []).Distinct().ToList();
        var snapshots = kinds.Count == 0 ? null : (await db.AgentSnapshots.AsNoTracking().Where(s => ids.Contains(s.AgentId) && kinds.Contains(s.Kind)).Select(s => new { s.AgentId, s.Kind, s.DataJson }).ToListAsync(ct)).ToLookup(s => s.AgentId, s => (s.Kind, s.DataJson));
        var tracker = Service<AgentConnectionTracker>(db);
        var reboots = Service<RebootRules>(db);
        var sites = Any("maintenance") ? await Customers.Maintenance.SitesAsync(db, now, ct) : [];

        foreach (var a in rows)
        {
            var f = all[a.Id];
            void Put(string key, Func<Fact?> get)
            {
                if (!wanted.Contains(key)) return;
                try { if (get() is { } fact) f[key] = fact; }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or OverflowException) { }
            }
            var (windows, mac, seen) = (a.OsPlatform == "windows", a.OsPlatform == "macos", a.LastInventoryUtc is not null);
            var online = tracker?.IsConnected(a.Id) ?? a.LastSeenUtc > now.AddMinutes(-3);
            Put("vmKind", () => Virtual.MachineKind.Of(a).Kind is { } kind ? Fact.Text(kind) : null);
            Put("winVersion", () => seen ? Fact.Text(windows ? a.OsDisplayVersion : a.OsBuild ?? a.OsVersion) : null);
            Put("osBuild", () => seen ? windows ? Fact.Text(a.OsBuild) : Fact.None : null);
            Put("osEdition", () => seen ? windows ? Fact.Text(Edition(a.OsDescription)) : Fact.None : null);
            Put("ram", () => a.TotalMemoryBytes > 0 ? Fact.Of(Math.Round(a.TotalMemoryBytes / 1073741824d)) : null);
            Put("cpu", () => a.CpuModel.Length > 0 ? Fact.Text(a.CpuModel) : null);
            Put("cores", () => a.CpuCores > 0 ? Fact.Of(a.CpuCores) : null);
            Put("agentVersion", () => a.AgentVersion.Length > 0 ? Fact.Text(a.AgentVersion) : null);
            Put("since", () => Fact.Of((now - a.CreatedUtc).TotalDays));
            Put("online", () => Fact.Of(online));
            Put("notSeen", () => online ? Fact.Of(0) : a.LastSeenUtc is { } last ? Fact.Of((now - last).TotalDays) : null);
            Put("uptime", () => a.BootTimeUtc is { } boot ? online ? Fact.Of(Math.Max(0, (now - boot).TotalDays)) : null : null);
            Put("maintenance", () => Fact.Of(Customers.Maintenance.Covers(a, sites, now)));
            Put("lastUser", () => a.LastUser is { Length: > 0 } user ? Fact.Text(user) : null);
            Put("publicIp", () => (a.PublicIp ?? a.LastRemoteIp) is { Length: > 0 } ip ? Fact.Text(ip) : null);
            Put("softwareCount", () => a.SoftwareJson is { } json ? Fact.Of(AssignmentLoader.ParseSoftware(json).Count) : null);
            Put("user", () => a.SessionsJson is null || !online ? null : Fact.List(DeviceSessions.Parse(a.SessionsJson)?.Users.Select(u => u.User) ?? []));

            if (health && Read<AgentHealthDto>(a.HealthJson) is { } h)
            {
                Put("restart", () => (reboots is null ? h.RebootPending : reboots.Pending(h)) is { } pending ? Fact.Of(pending) : null);
                Put("updates", () => h.OsUpdates is null && h.AppUpdates is null ? null : Fact.Of((h.OsUpdates ?? 0) + (h.AppUpdates ?? 0)));
                var scanners = h.Security?.Antivirus;
                Put("antivirus", () => !windows ? Fact.None : scanners is null ? null : Fact.List(scanners.Select(s => s.Name)));
                Put("antivirusActive", () => !windows ? Fact.None : scanners is null ? null : Fact.Of(scanners.Any(s => s.Active)));
                Put("antivirusCurrent", () => !windows ? Fact.None : scanners?.Where(s => s.Active).ToList() switch { null => null, [] => Fact.Of(false), var on when on.Any(s => s.Outdated == false) => Fact.Of(true), var on when on.Any(s => s.Outdated is null) => null, _ => Fact.Of(false) });
                Put("bitlocker", () => windows ? h.Security?.BitLocker is { } locked ? Fact.Of(locked) : null : mac ? null : Fact.None);
            }
            if (drives && Read<List<DriveDto>>(a.DrivesJson) is { Count: > 0 } disks && (disks.FirstOrDefault(d => d.IsSystem) ?? disks[0]) is { TotalBytes: > 0 } system)
            {
                Put("diskFree", () => Fact.Of(system.FreeBytes / 1073741824d));
                Put("diskFreePercent", () => Fact.Of(100d * system.FreeBytes / system.TotalBytes));
                // Ob es eine SSD ist, steht nur dabei, wenn der Agent die Bauart lesen konnte.
                Put("diskType", () => system.Ssd ? Fact.Text("ssd") : system.Kind is { Length: > 0 } ? Fact.Text("hdd") : null);
            }
            if (users && Read<List<LocalUserDto>>(a.UsersJson) is { } accounts)
            {
                Put("localAdmin", () => Fact.List(accounts.Where(u => u is { Admin: true, Enabled: true }).Select(u => u.Name)));
                Put("userCount", () => Fact.Of(accounts.Count(u => u.Enabled)));
            }
            if (hardware)
            {
                var parts = Read<HardwareDto>(a.HardwareJson);
                var up = parts?.Adapters?.Where(n => n.Up).ToList();
                Put("age", () => parts?.Firmware is not { } bios ? null : Date(bios.BiosDate) is { } made ? Fact.Of((now - made).TotalDays / 365.25) : Fact.None);
                Put("biosVersion", () => parts?.Firmware is { } bios ? Fact.Text(bios.BiosVersion) : null);
                Put("monitor", () => parts?.Monitors is { } screens ? Fact.List(screens.Select(m => $"{(m.Name.Contains(m.Manufacturer ?? "\0", StringComparison.OrdinalIgnoreCase) ? "" : m.Manufacturer)} {m.Name}")) : null);
                Put("gateway", () => up is null ? null : Fact.List(up.SelectMany(n => n.Gateways)));
                Put("dns", () => up is null ? null : Fact.List(up.SelectMany(n => n.Dns)));
                Put("connection", () => up is null ? null : Fact.Text((up.FirstOrDefault(n => n.Primary) ?? up.FirstOrDefault(n => n.Gateways.Count > 0))?.Type));
                Put("vpn", () => up is null ? null : Fact.Of(up.Any(n => n.Type == "tunnel" || Vpn.Any(v => $"{n.Name} {n.Description}".Contains(v, StringComparison.OrdinalIgnoreCase)))));
                var addresses = (Read<List<NetworkAdapterDto>>(a.NetworkJson)?.Where(n => n.Up).SelectMany(n => n.IPv4) ?? []).Concat(up?.SelectMany(n => n.Addresses) ?? []).ToList();
                Put("ip", () => addresses.Count > 0 ? Fact.List(addresses.Select(i => i.Split('/')[0])) : null);
            }
            if (snapshots is null) continue;
            var mine = snapshots[a.Id].ToDictionary(s => s.Kind, s => s.DataJson);
            List<JsonElement>? Rows(string kind) => mine.GetValueOrDefault(kind) is { } json && Element(json) is { ValueKind: JsonValueKind.Array } list ? [.. list.EnumerateArray()] : null;
            string? Of(string kind, string title) => Rows(kind)?.FirstOrDefault(r => Text(r, "name") == title || Text(r, "title") == title) is { ValueKind: JsonValueKind.Object } row ? Text(row, "value") ?? Text(row, "state") : null;
            var secured = mine.ContainsKey(AgentActions.SystemSecurity);
            Put("tpm", () => Of(AgentActions.SystemSecurity, "TPM") is { } tpm ? Fact.Of(!tpm.StartsWith("Nicht", StringComparison.Ordinal) && !tpm.Contains("nicht aktiv", StringComparison.Ordinal)) : null);
            Put("secureBoot", () => Of(AgentActions.SystemSecurity, "Secure Boot") is { } boot ? Fact.Of(boot == "An") : null);
            Put("osLanguage", () => Of(AgentActions.SystemSecurity, "Sprache") is { } language ? Fact.Text(language) : null);
            Put("firewall", () => (Of(AgentActions.SystemSecurity, "Firewall") ?? Of("sys.macsecurity", "Firewall")) is { } wall ? Fact.Of(wall == "An") : null);
            if (mac) Put("bitlocker", () => Of("sys.macsecurity", "FileVault") is { } vault ? Fact.Of(vault == "An") : null);
            Put("battery", () => Rows("sys.battery") is { } packs ? packs.Select(b => Number(b, "health")).Where(n => n is not null).DefaultIfEmpty(null).Min() is { } left ? Fact.Of(left) : Fact.None : a.IsLaptop == false && seen ? Fact.None : null);
            Put("printer", () => Rows(AgentActions.SystemPrinters) is { } printers ? Fact.List(printers.Select(p => Text(p, "name"))) : null);
            Put("attached", () => Rows("sys.attached") is { } plugged ? Fact.List(plugged.Select(p => $"{Text(p, "title")} ({string.Join(", ", new[] { Text(p, "maker"), Text(p, "kind") }.Where(x => x is not null))})")) : null);
            Put("openPort", () => Rows(AgentActions.SystemPorts) is { } ports ? Fact.List(ports.Where(p => !Flag(p, "local")).Select(p => $"{Number(p, "port"):0}")) : null);
            Put("share", () => Rows(AgentActions.SystemShares) is { } shares ? Fact.List(shares.Select(s => Text(s, "name"))) : null);
            Put("certificate", () => Rows("sys.certs") is not { } certs ? null : certs.Where(c => Flag(c, "hasKey") && !Flag(c, "ca")).Select(c => Date(Text(c, "to"))).Where(t => t > now.AddDays(-60)).Min() is { } ends ? Fact.Of((ends - now).TotalDays) : Fact.None);
            Put("lastUsed", () => Rows("sys.usage") is { } used ? new(Pairs: [.. used.Select(u => KeyValuePair.Create(Text(u, "title") ?? "", Number(u, "last") is { } at ? (now - DateTimeOffset.FromUnixTimeMilliseconds((long)at)).TotalDays : (double?)null))]) : !windows && seen ? Fact.None : null);
            Put("task", () => mine.GetValueOrDefault("auto.list") is null && Rows("sys.cron") is null ? null
                : Fact.List((mine.GetValueOrDefault("auto.list") is { } auto && Element(auto) is { ValueKind: JsonValueKind.Object } box && box.TryGetProperty("items", out var items) ? items.EnumerateArray().Where(i => Text(i, "type") == "task").Select(i => Text(i, "name")) : [])
                    .Concat(Rows("sys.cron")?.Select(r => Text(r, "title")) ?? [])));
            Put("entra", () => windows ? Rows("sys.entra") is { } joined ? Fact.Of(joined.Any(r => Text(r, "kind")?.StartsWith("Entra ID", StringComparison.Ordinal) == true && Text(r, "state") is "Verbunden" or "Mitglied" or "Registriert")) : secured ? null : null : seen ? Fact.Of(false) : null);
        }

        void Give(IEnumerable<(Guid Agent, string Key, Fact Fact)> facts) { foreach (var (agent, key, fact) in facts) if (all.TryGetValue(agent, out var mine)) mine[key] = fact; }

        if (Any("alarm")) { var open = (await db.CheckAlarms.AsNoTracking().Where(c => c.EndedUtc == null && ids.Contains(c.DeviceId)).Join(db.Checks, c => c.CheckId, c => c.Id, (c, k) => new { c.DeviceId, k.Name }).ToListAsync(ct)).ToLookup(c => c.DeviceId, c => c.Name); Give(ids.Select(i => (i, "alarm", Fact.List(open[i])))); }
        if (Any("check")) { var known = (await db.CheckStates.AsNoTracking().Where(c => ids.Contains(c.DeviceId)).Join(db.Checks.Where(k => k.Enabled), c => c.CheckId, c => c.Id, (c, k) => new { c.DeviceId, k.Name }).ToListAsync(ct)).ToLookup(c => c.DeviceId, c => c.Name); Give(ids.Select(i => (i, "check", Fact.List(known[i])))); }
        if (Any("jobDone", "jobFailed"))
        {
            var runs = (await db.JobRuns.AsNoTracking().Where(r => ids.Contains(r.AgentId) && r.FinishedUtc != null).GroupBy(r => new { r.AgentId, r.JobId }).Select(g => g.OrderByDescending(r => r.FinishedUtc).Select(r => new { r.AgentId, r.State, Name = r.Job!.Name }).First()).ToListAsync(ct)).ToLookup(r => r.AgentId);
            Give(ids.Select(i => (i, "jobDone", Fact.List(runs[i].Where(r => r.State is JobRunEntity.Ok or JobRunEntity.Warning).Select(r => r.Name)))));
            Give(ids.Select(i => (i, "jobFailed", Fact.List(runs[i].Where(r => r.State == JobRunEntity.Failed).Select(r => r.Name)))));
        }
        if (Any("vulnerability", "exploited"))
        {
            var found = db.VulnFindings.AsNoTracking().Join(db.VulnPrograms.Where(p => ids.Contains(p.AgentId) && p.IgnoredBy == null), v => v.ProgramId, p => p.Id, (v, p) => new { p.AgentId, v.Cve });
            // Ohne Scan ist nichts bekannt. Mit Scan und ohne Funde ist alles in Ordnung.
            var scanned = await db.VulnScans.AsNoTracking().Where(s => ids.Contains(s.AgentId) && s.CheckedUtc != null).Select(s => s.AgentId).ToListAsync(ct);
            if (wanted.Contains("vulnerability"))
            {
                var worst = await found.Join(db.VulnCves, x => x.Cve, c => c.Id, (x, c) => new { x.AgentId, c.Severity }).GroupBy(x => x.AgentId).Select(g => new { g.Key, Most = g.Max(x => x.Severity) }).ToDictionaryAsync(x => x.Key, x => x.Most, ct);
                Give(scanned.Select(i => (i, "vulnerability", Fact.Of(worst.GetValueOrDefault(i)))));
            }
            if (wanted.Contains("exploited"))
            {
                var hit = (await found.Where(x => db.VulnExploited.Any(e => e.Cve == x.Cve)).Select(x => x.AgentId).Distinct().ToListAsync(ct)).ToHashSet();
                Give(scanned.Select(i => (i, "exploited", Fact.Of(hit.Contains(i)))));
            }
        }
        if (Any("backupAge"))
        {
            var states = await BackupCache.ReadAsync(db, ids, ct);
            foreach (var a in rows)
            {
                var jobs = states.GetValueOrDefault(a.Id).State?.Jobs.Where(j => !j.IsTask).ToList();
                if (jobs is null || jobs.Count == 0) { if (a.LastInventoryUtc is not null) all[a.Id]["backupAge"] = Fact.None; continue; }
                // Noch keine einzige gute Sicherung zählt wie eine uralte.
                all[a.Id]["backupAge"] = Fact.Of(jobs.Max(j => j.Good) is { } good ? (now - DateTimeOffset.FromUnixTimeMilliseconds(good)).TotalDays : 9999);
            }
        }
        if (Any("warranty"))
        {
            var dates = await db.CustomFieldValues.AsNoTracking().Where(v => ids.Contains(v.TargetId) && db.CustomFields.Any(f => f.Id == v.FieldId && f.Type == "date" && EF.Functions.ILike(f.Name, "%garantie%"))).Select(v => new { v.TargetId, v.Value }).ToListAsync(ct);
            Give(dates.GroupBy(d => d.TargetId).Select(g => (g.Key, Ends: g.Max(d => Date(d.Value)))).Where(g => g.Ends is not null).Select(g => (g.Key, "warranty", Fact.Of(Math.Ceiling((g.Ends!.Value - now).TotalDays)))));
        }
        if (Any("adGroup")) Give((await DomainGroups.OfAsync(db, rows, ct)).Select(g => (g.Key, "adGroup", g.Value)));
        if (Any(MoreConditions.File, MoreConditions.Registry, MoreConditions.Script))
            Give((await db.ConditionValues.AsNoTracking().Where(v => ids.Contains(v.AgentId)).ToListAsync(ct)).Where(v => v.Yes is not null).Select(v => (v.AgentId, v.Key, new Fact(v.Value is null ? null : [v.Value], Yes: v.Yes))));

        var holds = !wanted.Any(MoreConditions.Settles) ? null : (await db.ConditionHolds.AsNoTracking().Where(h => ids.Contains(h.AgentId)).Select(h => new { h.AgentId, h.Key, h.Value }).ToListAsync(ct)).GroupBy(h => h.AgentId).ToDictionary(g => g.Key, g => g.ToDictionary(h => h.Key, h => h.Value));
        return (all, holds);
    }

    private static readonly string[] Vpn = ["WireGuard", "OpenVPN", "TAP-Windows", "Tailscale", "ZeroTier", "AnyConnect", "Fortinet", "GlobalProtect", "SonicWall", "NordLynx", "VPN"];

    /// <summary>„Windows 11 Pro“ → „Pro“, „Windows Server 2022 Datacenter“ → „Datacenter“.</summary>
    internal static string Edition(string os)
    {
        var words = os.Replace("Microsoft ", "", StringComparison.Ordinal).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var i = Array.FindLastIndex(words, w => w.Length > 0 && char.IsDigit(w[0]) || w is "R2" or "Vista" or "XP");
        return i < 0 || i == words.Length - 1 ? "" : string.Join(' ', words[(i + 1)..]);
    }

    /// <summary>Dienste des Servers. In Tests gibt es keine, dann gilt, was in der Datenbank steht.</summary>
    private static T? Service<T>(BastionDbContext db) where T : class
        => db.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider?.GetService(typeof(T)) as T;

    private static T? Read<T>(string? json) where T : class
    {
        try { return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }
    private static JsonElement Element(string json) { using var doc = JsonDocument.Parse(json); return doc.RootElement.Clone(); }
    private static string? Text(JsonElement row, string key) => row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } text ? text : null;
    private static double? Number(JsonElement row, string key) => row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    private static bool Flag(JsonElement row, string key) => row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;
    private static DateTimeOffset? Date(string? text) => DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    /// <summary>In welchen Gruppen ein Computer im Active Directory ist. Das Verzeichnis kann groß sein, gelesen wird es deshalb nur, wenn ein neuer Stand vorliegt.</summary>
    private static class DomainGroups
    {
        private static readonly ConcurrentDictionary<Guid, (DateTimeOffset At, string Domain, Dictionary<string, string[]> Computers)> Known = new();

        public static async Task<Dictionary<Guid, Fact>> OfAsync(BastionDbContext db, IReadOnlyList<AgentEntity> agents, CancellationToken ct)
        {
            const string kind = "ad.objects";
            var customers = await db.Agents.AsNoTracking().Where(a => a.Site != null).Select(a => new { a.Id, a.Site!.CustomerId }).ToDictionaryAsync(a => a.Id, a => a.CustomerId, ct);
            var stands = await db.AgentSnapshots.AsNoTracking().Where(s => s.Kind == kind).Select(s => new { s.AgentId, s.AtUtc }).ToListAsync(ct);
            foreach (var s in stands.Where(s => !Known.TryGetValue(s.AgentId, out var known) || known.At != s.AtUtc))
                if (await db.AgentSnapshots.AsNoTracking().Where(x => x.AgentId == s.AgentId && x.Kind == kind).Select(x => x.DataJson).FirstOrDefaultAsync(ct) is { } json && Read<AdObjectsDto>(json) is { Items: not null } data) Known[s.AgentId] = (s.AtUtc, DomainOf(data.BaseDn), Computers(data));
            Dictionary<Guid, Fact> result = [];
            foreach (var a in agents)
            {
                if (a.LastInventoryUtc is null) continue;
                // Ohne Domäne ist der Computer sicher in keiner Gruppe.
                if (a.OsPlatform == "windows" && a.Domain?.Contains('.') != true || a.OsPlatform != "windows" && string.IsNullOrEmpty(a.Domain)) { result[a.Id] = Fact.List([]); continue; }
                var found = stands.Where(s => customers.GetValueOrDefault(s.AgentId) == customers.GetValueOrDefault(a.Id) && Known.TryGetValue(s.AgentId, out var k) && k.Domain.Equals(a.Domain, StringComparison.OrdinalIgnoreCase)).Select(s => Known[s.AgentId].Computers).FirstOrDefault();
                if (found?.GetValueOrDefault((a.SystemHostname ?? a.Hostname).Split('.')[0]) is { } groups) result[a.Id] = Fact.List(groups);
            }
            return result;
        }

        private static string DomainOf(string dn) => string.Join('.', dn.Split(',').Select(p => p.Trim()).Where(p => p.StartsWith("DC=", StringComparison.OrdinalIgnoreCase)).Select(p => p[3..]));

        private static Dictionary<string, string[]> Computers(AdObjectsDto data)
        {
            Dictionary<string, string[]> result = new(StringComparer.OrdinalIgnoreCase);
            foreach (var pc in data.Items.Where(i => i.Kind == AdObjectKinds.Computer))
            {
                HashSet<int> seen = [];
                Queue<int> open = new(pc.Groups ?? []);
                while (open.TryDequeue(out var g))
                    if (g >= 0 && g < data.Items.Count && seen.Add(g)) foreach (var up in data.Items[g].Groups ?? []) open.Enqueue(up);
                result[(pc.Sam ?? pc.Name).TrimEnd('$')] = [.. seen.Select(g => data.Items[g].Name)];
            }
            return result;
        }
    }
}
