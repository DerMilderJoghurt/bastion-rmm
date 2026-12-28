using System.Text.Json;
using Bastion.Server.AdminPasswords;
using Bastion.Server.Agents;
using Bastion.Server.Dashboard;
using Bastion.Server.Data;
using Bastion.Server.Pages;
using Bastion.Server.Recent;
using Bastion.Server.RustDesk;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Infrastructure;

/// <summary>Eine Zeile in Hardware, BitLocker, Netzwerk oder RustDesk. Values sind Zahlen oder Texte, fehlende Angaben fehlen auch hier.</summary>
public sealed record InfraRow(Guid Id, string Name, bool Server, bool? Laptop, bool Online, string? Customer, Guid? CustomerId, string? Site, IReadOnlyDictionary<string, object> Values, bool Manage = false, string? Computer = null, string? Platform = null, IReadOnlyList<string>? Ops = null);

/// <summary>Die Geräte, die ein Benutzer in einem Bereich des Inventars sehen darf, und ihre Zeilen (ab 0.56.0).</summary>
public sealed class InfraDevices(BastionDbContext db, RebootRules reboots, AgentConnectionTracker tracker, IOptions<BastionOptions> options, RustDeskService rustDesk)
{
    /// <summary>„none“ steht für Geräte ohne Kunde.</summary>
    public const string Unassigned = "none";

    public sealed record Scope(string? Customer = null, string? Tag = null, string? Platform = null);

    public static IQueryable<AgentEntity> Query(BastionDbContext db, EffectiveAccess access, InfraSection section, Scope scope)
    {
        var query = UserAccess.FilterDevices(UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesViewInventory), access, section.Permission);
        query = query.Where(Picked.Parse(scope.Customer), x =>
        {
            var ids = x.Ids();
            var none = x.Contains(Unassigned);
            return a => a.Site == null ? none : ids.Contains(a.Site.CustomerId);
        });
        query = query.Where(Picked.Parse(scope.Tag), x =>
        {
            // Tags gehören zu den Kundendaten, also nur bei Kunden, die der Benutzer sehen darf.
            var customers = UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.CustomersView).Where(c => c.Tags.Any(t => x.Contains(t))).Select(c => c.Id);
            return a => a.Site != null && customers.Contains(a.Site.CustomerId);
        });
        query = query.Where(Picked.Parse(scope.Platform), x => a => x.Contains(a.OsPlatform));
        return query;
    }

    public Task<Guid[]> IdsAsync(EffectiveAccess access, InfraSection section, Scope scope, CancellationToken ct) => Query(db, access, section, scope).Select(a => a.Id).ToArrayAsync(ct);

    public async Task<(IReadOnlyList<InfraRow> Rows, IReadOnlyList<IndexModel.CustomColumn> Custom)> RowsAsync(EffectiveAccess access, InfraSection section, Scope scope, CancellationToken ct)
    {
        var query = Query(db, access, section, scope);
        if (KindOf(section) is { } kind) return (await SystemAsync(access, query, section, kind, ct), []);
        if (section.Key == "bitlocker") query = query.Where(a => a.OsPlatform == "windows");
        if (section.Key == "rustdesk")
            query = query.Where(a => db.RustDeskDevices.Any(r => r.AgentId == a.Id && (r.Wanted || r.Removing || r.Choice != null || r.State == RustDeskState.Present)));
        if (section.Key == "passwords") query = query.Where(a => db.AdminAccounts.Any(x => x.AgentId == a.Id && (x.State != AccountStates.Off || db.AdminPasswords.Any(p => p.AgentId == a.Id))));
        bool hardware = section.Key == "hardware", bitLocker = section.Key == "bitlocker";
        // Ohne Software, Dienste und Benutzer, die den größten Teil des Inventars ausmachen.
        var found = await query.Select(a => new
        {
            Agent = new AgentEntity
            {
                Id = a.Id, SiteId = a.SiteId, Hostname = a.Hostname, SystemHostname = a.SystemHostname, OsPlatform = a.OsPlatform, OsDescription = a.OsDescription, OsVersion = a.OsVersion, OsBuild = a.OsBuild,
                OsDisplayVersion = a.OsDisplayVersion, CpuModel = a.CpuModel, CpuCores = a.CpuCores, TotalMemoryBytes = a.TotalMemoryBytes, Manufacturer = a.Manufacturer, Model = a.Model,
                SerialNumber = a.SerialNumber, Domain = a.Domain, DeviceType = a.DeviceType, DeviceTypeOverride = a.DeviceTypeOverride, IsLaptop = a.IsLaptop, Virtualization = a.Virtualization, LastSeenUtc = a.LastSeenUtc,
                RemoteRuleJson = a.RemoteRuleJson, LastRemoteIp = a.LastRemoteIp, PublicIp = a.PublicIp, NetworkJson = a.NetworkJson, HardwareJson = a.HardwareJson, DrivesJson = hardware ? a.DrivesJson : null,
                HealthJson = bitLocker || section.Key == "support" ? a.HealthJson : null, BitLockerIssueJson = bitLocker ? a.BitLockerIssueJson : null,
            },
            Site = a.Site == null ? null : a.Site.Name, CustomerId = a.Site == null ? (Guid?)null : a.Site.CustomerId, Customer = a.Site == null ? null : a.Site.Customer!.Name,
        }).ToListAsync(ct);

        var custom = hardware ? await IndexModel.ExtraColumns.LoadAsync(db, found.Select(f => f.Agent).ToList(), ct, reboots) : null;
        var ids = found.Select(f => f.Agent.Id).ToArray();
        var volumes = bitLocker
            ? (await db.BitLockerKeys.AsNoTracking().Where(k => k.Current && ids.Contains(k.AgentId))
                .Select(k => new { k.AgentId, k.Drive, k.Label, k.Protected, k.Method, HasKey = k.Secret != null, k.LastSeenUtc, k.State }).ToListAsync(ct))
                .ToLookup(k => k.AgentId, k => new Volume(k.Drive, k.Label, k.Protected, k.Method, k.HasKey, k.LastSeenUtc, k.State))
            : null;
        var remote = section.Key == "rustdesk" ? await db.RustDeskDevices.AsNoTracking().Where(r => ids.Contains(r.AgentId)).ToDictionaryAsync(r => r.AgentId, ct) : null;
        var accounts = section.Key == "passwords" ? await db.AdminAccounts.AsNoTracking().Where(x => ids.Contains(x.AgentId)).ToDictionaryAsync(x => x.AgentId, ct) : null;
        var passwords = accounts is null ? null : (await db.AdminPasswords.AsNoTracking().Where(x => ids.Contains(x.AgentId) && x.RemovedUtc == null && x.State != PasswordStates.Old)
            .Select(x => new { x.AgentId, x.State, x.FromUtc }).ToListAsync(ct)).ToLookup(x => x.AgentId);
        var customerIds = found.Select(f => f.CustomerId).OfType<Guid>().Distinct().ToArray();
        var rules = remote is null ? null : (await db.Customers.AsNoTracking().Where(c => customerIds.Contains(c.Id) && c.RustDeskJson != null).Select(c => new { c.Id, c.RustDeskJson }).ToListAsync(ct))
            .ToDictionary(c => c.Id, c => RustDeskRule.Parse(c.RustDeskJson));
        var asked = remote is null ? null : await rustDesk.RemoteAsync(db, found.Select(f => f.Agent).ToList(), ct);
        var cutoff = DateTimeOffset.UtcNow - options.Value.OfflineAfter;
        var rows = found.OrderBy(f => f.Agent.Hostname, StringComparer.OrdinalIgnoreCase).Select(f =>
        {
            var a = f.Agent;
            var values = accounts is not null ? Passwords(accounts[a.Id], passwords![a.Id].FirstOrDefault(x => x.State == PasswordStates.Current)?.FromUtc, passwords[a.Id].Any(x => x.State == PasswordStates.Pending))
                : remote is not null
                ? RustDesk(remote[a.Id], RustDeskService.Effective((f.CustomerId is { } id ? rules!.GetValueOrDefault(id) : null) ?? rustDesk.Global, a, remote[a.Id].Access, asked?[a.Id]))
                : volumes is not null ? BitLocker(a, volumes[a.Id]) : hardware ? Hardware(a, custom!.Values(a, f.CustomerId)) : section.Key == "support" ? Support(a, DateOnly.FromDateTime(DateTime.UtcNow)) : section.Key == "age" ? Age(a, DateOnly.FromDateTime(DateTime.UtcNow)) : Network(a);
            return new InfraRow(a.Id, a.Hostname, a.ServerLike, a.IsNotebook, tracker.IsConnected(a.Id) && a.LastSeenUtc >= cutoff,
                f.Customer, f.CustomerId, f.Site, values, bitLocker && access.Has(Permissions.Any.BitLockerManage, f.CustomerId) || accounts is not null && access.Has(Permissions.Any.AdminPasswordsRotate, f.CustomerId), a.SystemHostname);
        }).ToList();
        // Der Prozessor einer virtuellen Maschine ist der des Hosts, ihr Alter sagt also nichts.
        if (section.Key == "age") rows = rows.Where(r => r.Values.Count > 0).ToList();
        return (rows, custom?.Catalog ?? []);
    }

    /// <summary>Bereiche aus dem Reiter „System“ (ab 0.70.4), eine Zeile je Eintrag.</summary>
    private static readonly Dictionary<string, string> SystemKinds = new() { ["certificates"] = AgentActions.SystemCertificates, ["shares"] = AgentActions.SystemShares, ["printers"] = AgentActions.SystemPrinters };

    /// <summary>Art des gespeicherten Stands, null = der Bereich kommt nicht aus dem Reiter „System“.</summary>
    internal static string? KindOf(InfraSection section) => section.Area?.Kind ?? SystemKinds.GetValueOrDefault(section.Key);

    private async Task<IReadOnlyList<InfraRow>> SystemAsync(EffectiveAccess access, IQueryable<AgentEntity> query, InfraSection section, string kind, CancellationToken ct)
    {
        var found = await (from a in query
                           join s in db.AgentSnapshots.AsNoTracking().Where(s => s.Kind == kind && s.DataJson != "[]") on a.Id equals s.AgentId
                           select new { a.Id, a.Hostname, a.SystemHostname, a.OsPlatform, Type = a.DeviceTypeOverride ?? a.DeviceType, a.IsLaptop, a.LastSeenUtc, Site = a.Site == null ? null : a.Site.Name, CustomerId = a.Site == null ? (Guid?)null : a.Site.CustomerId, Customer = a.Site == null ? null : a.Site.Customer!.Name, s.DataJson }).ToListAsync(ct);
        var (now, cutoff) = (DateTimeOffset.UtcNow, DateTimeOffset.UtcNow - options.Value.OfflineAfter);
        // Was der Benutzer in diesem Bereich tun darf, je Kunde gleich.
        var ops = found.Select(f => f.CustomerId ?? Guid.Empty).Distinct().ToDictionary(c => c, c => (IReadOnlyList<string>)[.. Queue.SystemOps.Allowed(kind, p => access.Has(p, c == Guid.Empty ? null : c))]);
        return found.OrderBy(f => f.Hostname, StringComparer.OrdinalIgnoreCase).SelectMany(f => (section.Area is null ? SystemValues(section.Key, f.DataJson, now) : AreaRows.Read(f.DataJson).Select(r => AreaRows.Short(kind, r)))
            .Select(v => new InfraRow(f.Id, f.Hostname, AgentEntity.IsServerLike(AgentEntity.Normalize(f.Type)), f.IsLaptop == true && AgentEntity.Normalize(f.Type) != NetworkDevices.NetworkDeviceKinds.AgentClass, tracker.IsConnected(f.Id) && f.LastSeenUtc >= cutoff, f.Customer, f.CustomerId, f.Site, v, Computer: f.SystemHostname, Platform: f.OsPlatform, Ops: ops[f.CustomerId ?? Guid.Empty]))).ToList();
    }

    public sealed record Target(Guid Id, string Name, string Platform, string? Computer, string? Customer, string? Site, bool Online, IReadOnlyList<string> Ops);

    /// <summary>Geräte mit gespeichertem Stand zu diesem Bereich, auf denen der Benutzer „save“ darf.</summary>
    public async Task<IReadOnlyList<Target>> TargetsAsync(EffectiveAccess access, InfraSection section, string kind, CancellationToken ct)
    {
        var found = await Query(db, access, section, new()).Where(a => db.AgentSnapshots.Any(s => s.AgentId == a.Id && s.Kind == kind))
            .Select(a => new { a.Id, a.Hostname, a.OsPlatform, a.SystemHostname, a.AgentVersion, CustomerId = a.Site == null ? (Guid?)null : a.Site.CustomerId, Customer = a.Site == null ? null : a.Site.Customer!.Name, Site = a.Site == null ? null : a.Site.Name }).ToListAsync(ct);
        return [.. found.Where(f => AgentFeatures.Supports(f.AgentVersion, kind switch { BackupAreas.Space => AgentFeatures.VeeamSpaceMinVersion, DefenderExclusions.Area => AgentFeatures.DefenderMinVersion, _ => AgentFeatures.ManageMinVersion }))
            .Select(f => new Target(f.Id, f.Hostname, f.OsPlatform, f.SystemHostname, f.Customer, f.Site, tracker.IsConnected(f.Id), [.. Queue.SystemOps.Allowed(kind, p => access.Has(p, f.CustomerId))]))
            .Where(t => t.Ops.Contains("save")).OrderByDescending(t => t.Online).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <param name="Reason">Warum das Gerät in der Liste fehlt.</param>
    public sealed record Missing(Guid Id, string Name, bool Server, string? Customer, string? Site, bool Online, string Reason);

    /// <summary>Geräte, von denen zu einem Bereich aus dem Reiter „System“ nichts oder nur ein alter Stand da ist (ab 0.71.0). Leer bei allen anderen Listen.</summary>
    public async Task<IReadOnlyList<Missing>> MissingAsync(EffectiveAccess access, InfraSection section, Scope scope, CancellationToken ct)
    {
        // Nur bei Firewalls oder Home Assistant, alle anderen fehlen dort zu Recht.
        if (KindOf(section) is not { } kind || SystemAreas.IsSpecial(kind)) return [];
        var found = await Query(db, access, section, scope).Select(a => new
        {
            a.Id, a.Hostname, a.AgentVersion, a.InventoryErrorsJson, a.LastSeenUtc, Windows = a.OsPlatform == "windows", Type = a.DeviceTypeOverride ?? a.DeviceType, Site = a.Site == null ? null : a.Site.Name, Customer = a.Site == null ? null : a.Site.Customer!.Name,
            Has = db.AgentSnapshots.Any(s => s.AgentId == a.Id && s.Kind == kind), Any = db.AgentSnapshots.Any(s => s.AgentId == a.Id && AgentActions.SystemKinds.Contains(s.Kind)),
        }).ToListAsync(ct);
        var cutoff = DateTimeOffset.UtcNow - options.Value.OfflineAfter;
        return found.Select(f => (Row: f, Reason: MissingReason(section.Area?.Kind == BackupAreas.Space && f.Windows && !AgentFeatures.Supports(f.AgentVersion, AgentFeatures.VeeamSpaceMinVersion) ? AgentFeatures.VeeamSpaceMinVersion : section.Area is not null && AgentFeatures.AreaMinVersion(section.Area.Kind) is var area && !AgentFeatures.Supports(f.AgentVersion, area) ? area : AgentFeatures.SystemMinVersion, f.AgentVersion, SnapshotStore.ParseErrors(f.InventoryErrorsJson).GetValueOrDefault(kind), f.Has, f.Any))).Where(f => f.Reason is not null)
            .OrderBy(f => f.Row.Hostname, StringComparer.OrdinalIgnoreCase)
            .Select(f => new Missing(f.Row.Id, f.Row.Hostname, AgentEntity.IsServerLike(AgentEntity.Normalize(f.Row.Type)), f.Row.Customer, f.Row.Site, tracker.IsConnected(f.Row.Id) && f.Row.LastSeenUtc >= cutoff, f.Reason!)).ToList();
    }

    /// <param name="needed">So neu muss der Agent für diesen Bereich sein.</param>
    /// <param name="has">Zu diesem Bereich ist ein Stand gespeichert.</param>
    /// <param name="any">Zu irgendeinem Bereich ist einer gespeichert: Fehlt dieser dann ohne Fehler, gibt es ihn auf dem Gerät nicht.</param>
    internal static string? MissingReason(string needed, string agentVersion, string? error, bool has, bool any)
        => !string.IsNullOrEmpty(error) ? $"Nicht lesbar: {error}{(has ? " Die Liste zeigt den Stand davor." : "")}"
            : has ? null
            : !AgentFeatures.Supports(agentVersion, needed) ? $"Agent {agentVersion} ist zu alt, nötig ist {needed}"
            : any ? null
            : "Noch keine Inventarisierung mit dem neuen Agent";

    internal static IEnumerable<Dictionary<string, object>> SystemValues(string section, string json, DateTimeOffset now)
    {
        Dictionary<string, object> Of(params (string Key, object? Value)[] values) => values.Where(v => v.Value is not (null or "")).ToDictionary(v => v.Key, v => v.Value!);
        return section switch
        {
            "certificates" => (Json<List<CertificateDto>>(json, JsonSerializerOptions.Web) ?? []).Select(c =>
            {
                var days = (int)Math.Floor((c.To - now).TotalDays);
                return Of(("subject", c.Subject), ("names", c.Names), ("from", c.From.ToUnixTimeMilliseconds()), ("thumbprint", c.Thumbprint), ("expires", c.To.ToUnixTimeMilliseconds()), ("state", days < 0 ? "Abgelaufen" : days < Certificates.CertificateRules.Default.Warn ? "Läuft bald ab" : "Gültig"),
                    ("note", days < 0 ? null : days == 1 ? "noch 1 Tag" : $"noch {days} Tage"), ("issuer", c.Issuer == c.Subject ? "Selbst ausgestellt" : c.Issuer), ("store", c.Store), ("uses", c.Uses switch { { Count: > 0 } uses => string.Join(", ", uses), { } => "Niemand", _ => null }), ("key", c.HasKey switch { true => "Vorhanden", false => "Nein", _ => null }));
            }),
            "shares" => (Json<List<ShareDto>>(json, JsonSerializerOptions.Web) ?? []).Select(s => Of(("share", s.Name), ("path", s.Path), ("type", s.Type), ("hidden", s.Hidden ? "Ja" : "Nein"), ("description", s.Description))),
            _ => (Json<List<PrinterDto>>(json, JsonSerializerOptions.Web) ?? []).Select(p => Of(("printer", p.Name), ("driver", p.Driver), ("port", p.Port), ("standard", p.Default ? "Ja" : "Nein"), ("shared", p.Shared ? "Ja" : "Nein"), ("status", p.Status),
                ("address", p.Address), ("shareName", p.ShareName), ("location", p.Location), ("comment", p.Comment), ("jobs", p.Jobs), ("paused", p.Paused == true ? "Ja" : null), ("locked", p.Locked))),
        };
    }

    internal static Dictionary<string, object> Hardware(AgentEntity a, IReadOnlyDictionary<string, string> extra)
    {
        var o = Overview(a);
        var v = new Dictionary<string, object>();
        var os = OsParts.Of(a);
        Put(v, "os", os.Name);
        Put(v, "osFeature", os.Feature);
        Put(v, "osBuild", os.Build);
        if (a.TotalMemoryBytes > 0) v["ram"] = a.TotalMemoryBytes;
        if (Json<List<DriveDto>>(a.DrivesJson, JsonSerializerOptions.Default) is { } drives && CockpitMetrics.StorageOf(drives) is > 0 and var storage) v["storage"] = storage;
        Put(v, "cpu", o.Cpu);
        if ((o.PhysicalCores ?? o.LogicalCores) is { } cores) v["cores"] = cores;
        if (o.LogicalCores is { } threads) v["threads"] = threads;
        Put(v, "gpu", o.Gpu);
        // Einzeln für die Anzeige untereinander, ein Name kann selbst ein Komma enthalten.
        if (Json<HardwareDto>(a.HardwareJson, JsonSerializerOptions.Web)?.Gpus is { Count: > 1 } cards) v["gpus"] = cards.Select(g => DeviceOverview.GpuName(g.Name)).Distinct().ToList();
        Put(v, "manufacturer", a.Manufacturer);
        Put(v, "model", a.Model);
        Put(v, "serial", a.SerialNumber);
        Put(v, "class", a.EffectiveDeviceType);
        Put(v, "virtual", o.Virtualization);
        Put(v, "machine", Virtual.MachineKind.Of(a).Group);
        if (a.IsLaptop is not null) v["laptop"] = a.IsNotebook ? "Ja" : "Nein";
        if (a.LastSeenUtc is { } seen) v["seen"] = seen.ToUnixTimeMilliseconds();
        foreach (var (key, value) in extra) if (key.StartsWith("cf:", StringComparison.Ordinal)) v[key] = value;
        return v;
    }

    /// <summary>Ende der Updates (ab 0.71.0). Kennt Bastion die Ausgabe nicht, steht dort „Unbekannt“ und kein geschätztes Datum.</summary>
    internal static Dictionary<string, object> Support(AgentEntity a, DateOnly today)
    {
        var v = new Dictionary<string, object>();
        Put(v, "os", a.OsDescription);
        if (Updates.OsSupport.For(a) is not { } s)
        {
            v["state"] = "Unbekannt";
            v["text"] = a.OsPlatform == "macos" ? "Apple veröffentlicht kein festes Ende für macOS." : "Zu dieser Ausgabe kennt Bastion kein Datum.";
            return v;
        }
        v["state"] = s.Level switch { "bad" => "Abgelaufen", "warn" => "Endet bald", _ => "Unterstützt" };
        v["text"] = s.Text;
        v["release"] = s.Name;
        Put(v, "newer", s.Newer);
        if (s.End is not { } end) return v;
        v["end"] = new DateTimeOffset(end.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero).ToUnixTimeMilliseconds();
        var days = end.DayNumber - today.DayNumber;
        v["note"] = days < 0 ? $"seit {(days == -1 ? "1 Tag" : $"{Numbers.De(-days)} Tagen")}" : days == 1 ? "noch 1 Tag" : $"noch {Numbers.De(days)} Tage";
        return v;
    }

    /// <summary>Geschätztes Alter (ab 0.78.0). Bei virtuellen Maschinen ist der Prozessor der des Hosts, sie fehlen in dieser Liste.</summary>
    internal static Dictionary<string, object> Age(AgentEntity a, DateOnly today)
    {
        var (o, v) = (Overview(a), new Dictionary<string, object>());
        if (Virtual.MachineKind.Of(a).IsVirtual) return v;
        var bios = Json<HardwareDto>(a.HardwareJson, JsonSerializerOptions.Web)?.Firmware?.BiosDate;
        Put(v, "cpu", o.Cpu);
        Put(v, "model", string.Join(' ', new[] { a.Manufacturer, a.Model }.Where(x => !string.IsNullOrWhiteSpace(x))));
        Put(v, "serial", a.SerialNumber);
        if (DateTime.TryParse(bios, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var date)) v["bios"] = new DateTimeOffset(date.Date.AddHours(12), TimeSpan.Zero).ToUnixTimeMilliseconds();
        if (DeviceAge.Of(o.Cpu, bios, a.Model, today) is not { } age) { v["state"] = "Unbekannt"; return v; }
        (v["state"], v["age"], v["year"], v["source"]) = (age.State, age.Years, age.Year, age.Source);
        return v;
    }

    internal static Dictionary<string, object> Network(AgentEntity a)
    {
        var o = Overview(a);
        var v = new Dictionary<string, object>();
        Put(v, "ip", o.PrivateIp);
        Put(v, "mac", o.Mac);
        Put(v, "gateway", o.Gateway);
        Put(v, "dns", o.DnsServers);
        Put(v, "publicIp", o.PublicIp);
        Put(v, "domain", a.Domain);
        return v;
    }

    /// <summary>Stand von RustDesk (ab 0.64.0). Das Passwort selbst kommt nie mit, nur ob eines hinterlegt ist.</summary>
    internal static Dictionary<string, object> RustDesk(RustDeskDeviceEntity row, string access)
    {
        var existing = row.Choice == RustDeskService.UseExisting;
        // Vorhandenes, über das noch niemand entschieden hat, richtet sich nicht nach Bastion.
        var foreign = existing || row.Choice == RustDeskService.Leave || row is { Wanted: false, Choice: null };
        var v = new Dictionary<string, object>
        {
            ["access"] = foreign ? "Vorhandenes RustDesk" : RustDeskRule.Label(access),
            ["password"] = row.Removing ? "Kein Passwort"
                : foreign ? existing && row.ExistingSecret is not null ? "Eingetragen" : "Nicht bekannt"
                : access == RustDeskRule.Unattended ? row.Secret is not null ? "Hinterlegt" : "Noch keines" : "Kein Passwort",
            ["state"] = row.Removing ? "Wird deinstalliert" : row.State switch
            {
                RustDeskState.Ready => "Bereit",
                RustDeskState.Present => row.Choice is null ? "Nicht entschieden" : "Bereit",
                RustDeskState.Failed or RustDeskState.Unsupported => "Fehler",
                _ when row.Choice == RustDeskService.Leave => "Bleibt unberührt",
                RustDeskState.Waiting => "Wartet",
                _ => "Wird installiert",
            },
        };
        Put(v, "id", row.RustDeskId);
        Put(v, "version", row.Version);
        return v;
    }

    /// <summary>Stand des verwalteten Admin-Kontos (ab 0.70.0), ohne Kennwort.</summary>
    internal static Dictionary<string, object> Passwords(AdminAccountEntity row, DateTimeOffset? changed, bool open)
    {
        var excluded = AdminPasswordViews.Excluded(row.State);
        var v = new Dictionary<string, object> { ["state"] = AdminPasswordViews.Describe(row.State, open, row.RequestedBy is not null).Label };
        if (!excluded) Put(v, "account", row.Account);
        if (row.State is AccountStates.Failed or AccountStates.OldAgent) Put(v, "note", row.Message);
        if (changed is { } at) v["changed"] = at.ToUnixTimeMilliseconds();
        if (row.ViewedUtc is { } viewed) { v["viewed"] = viewed.ToUnixTimeMilliseconds(); Put(v, "viewedBy", row.ViewedBy); }
        if (changed is not null || open) v["has"] = "1";
        if (row.State != AccountStates.Off && !excluded) v["managed"] = "1";
        return v;
    }

    public sealed record Volume(string Drive, string? Label, bool? Protected, string? Method, bool HasKey, DateTimeOffset Seen, string? State = null);

    /// <summary>
    /// Ein Gerät mit allen Laufwerken in einer Zeile (ab 0.58.0). Je Laufwerk zählt nur die neueste Meldung. „drives“ ist für die
    /// Anzeige, die übrigen Werte fassen zusammen und dienen zum Filtern und Sortieren.
    /// </summary>
    internal static Dictionary<string, object> BitLocker(AgentEntity a, IEnumerable<Volume> volumes)
    {
        var drives = volumes.GroupBy(x => x.Drive, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var latest = g.MaxBy(x => x.Seen)!;
            // Ein unverschlüsseltes Laufwerk braucht keinen Schlüssel.
            var key = g.Any(x => x.HasKey) ? "Hinterlegt" : latest.Protected == true || latest.State is BitLockerStates.Suspended or BitLockerStates.Encrypting or BitLockerStates.EncryptPaused ? "Fehlt" : "Nicht nötig";
            return new { drive = g.Key, label = latest.Label, protection = Protection(latest.Protected, latest.State), method = latest.Method, key, latest.Seen };
        }).ToList();
        var issue = Agents.BitLockerIssue.Read(a.BitLockerIssueJson);
        if (drives.Count == 0)
        {
            if (issue is not null) return new() { ["protection"] = issue.Label, ["key"] = "Unbekannt", ["note"] = issue.Sentence, ["seen"] = issue.At.ToUnixTimeMilliseconds() };
            var system = HealthStore.Parse(a.HealthJson)?.Security?.BitLocker;
            return new() { ["protection"] = Protection(system), ["note"] = "Laufwerke noch nicht gemeldet", ["key"] = system == false ? "Nicht nötig" : "Unbekannt" };
        }
        var v = new Dictionary<string, object>
        {
            ["drives"] = drives.Select(d => new { d.drive, d.label, d.protection }).ToList(),
            ["drive"] = string.Join(", ", drives.Select(d => $"{d.drive} {d.protection}")),
            ["protection"] = Overall(drives.Select(d => d.protection).ToList()),
            ["key"] = drives.Any(d => d.key == "Fehlt") ? "Fehlt" : drives.Any(d => d.key == "Hinterlegt") ? "Hinterlegt" : "Nicht nötig",
            ["seen"] = drives.Max(d => d.Seen).ToUnixTimeMilliseconds(),
        };
        // Die Angaben sind dann von früher.
        if (issue is not null) v["note"] = $"{issue.Label} seit {TimeZoneInfo.ConvertTime(issue.At, TimeZoneInfo.Local):dd.MM.yyyy}";
        Put(v, "method", string.Join(", ", drives.Select(d => d.method).Where(m => !string.IsNullOrWhiteSpace(m)).Distinct()));
        return v;
    }

    /// <summary>Schutz des ganzen Geräts: Was gerade läuft oder angehalten ist, geht vor.</summary>
    internal static string Overall(IReadOnlyList<string> drives)
        => new[] { "Angehalten", "Wird entschlüsselt", "Wird verschlüsselt" }.FirstOrDefault(drives.Contains)
           ?? (drives.Distinct().Count() == 1 ? drives[0] : drives.Contains("Geschützt") ? "Teilweise geschützt" : "Nicht geschützt");

    internal static string Protection(bool? on, string? state = null) => state switch
    {
        BitLockerStates.Suspended => "Angehalten",
        BitLockerStates.Encrypting or BitLockerStates.EncryptPaused => "Wird verschlüsselt",
        BitLockerStates.Decrypting or BitLockerStates.DecryptPaused => "Wird entschlüsselt",
        _ => Protection(on),
    };

    private static string Protection(bool? on) => on switch { true => "Geschützt", false => "Nicht geschützt", null => "Unbekannt" };

    private static DeviceOverview Overview(AgentEntity a)
        => DeviceOverview.From(a, Json<HardwareDto>(a.HardwareJson, JsonSerializerOptions.Web), Json<List<NetworkAdapterDto>>(a.NetworkJson, JsonSerializerOptions.Default) ?? []);

    private static T? Json<T>(string? json, JsonSerializerOptions options) where T : class
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<T>(json, options); }
        catch (JsonException) { return null; }
    }

    private static void Put(Dictionary<string, object> values, string key, string? value) { if (!string.IsNullOrWhiteSpace(value)) values[key] = value.Trim(); }
}
