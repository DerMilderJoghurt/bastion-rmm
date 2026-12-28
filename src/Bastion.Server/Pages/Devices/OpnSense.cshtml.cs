using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Firewalls;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>Eine OPNsense von innen (ab 0.85.0): alle Bereiche ansehen und ändern, Sicherungen, Gutscheine und Verkehr.</summary>
public sealed class OpnSenseModel(BastionDbContext db, UserAccess userAccess, AgentConnectionTracker tracker, OpnReader reader, OpnChanges changes, OpnFlows flows, ConfigBackups backups, RemoteGate gate, AuditLog audit, TimeProvider time) : PageModel
{
    public AgentEntity Device { get; private set; } = new();
    public bool Online { get; private set; }
    public bool CanManage { get; private set; }
    public bool CanBackup { get; private set; }
    /// <summary>Warum eine Regel das Steuern sperrt.</summary>
    public string? Locked { get; private set; }
    public string? Version { get; private set; }
    /// <summary>Warum es noch nichts zu sehen gibt.</summary>
    public string? Empty { get; private set; }

    private string Who => User.Identity?.Name ?? "Bastion";
    private static JsonResult Answer(ChangeResult r) => new(new { ok = r.State == ChangeResult.Done, state = r.State, message = r.Message, fields = r.State == ChangeResult.Failed ? r.Output : null, id = r.NewId });
    private static JsonResult Say(bool ok, string message) => new(new { ok, state = ok ? ChangeResult.Done : ChangeResult.Failed, message });

    private async Task<IActionResult?> AuthorizeAsync(Guid id, string permission, CancellationToken ct)
    {
        var agent = await db.Agents.Include(a => a.Site!.Customer).FirstOrDefaultAsync(a => a.Id == id, ct);
        var access = await userAccess.GetAsync(ct);
        var customer = agent?.Site?.CustomerId;
        if (agent is null || !access.Has(Permissions.DevicesView, customer)) return NotFound();
        if (!access.Has(permission, customer)) return Forbid();
        Device = agent;
        (CanManage, CanBackup, Online) = (access.Has(Permissions.Any.OpnSenseManage, customer), access.Has(Permissions.Any.ConfigBackup, customer), tracker.IsConnected(id));
        Locked = CanManage ? await gate.DenyAsync(agent, ct, RemoteFunctions.Router) : null;
        return Locked is not null && RemoteFunctions.For(permission) == RemoteFunctions.Router ? Answer(ChangeResult.No(Locked)) : null;
    }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesViewOpnsense, ct) is { } denied) return denied;
        if (SmallAgents.SystemOf(Device) != "opnsense") return Redirect($"/devices/{id}");
        var row = await db.Firewalls.AsNoTracking().Where(f => f.AgentId == id).Select(f => new { f.Version, f.Problem, Read = f.DataJson != null }).FirstOrDefaultAsync(ct);
        Version = row?.Version;
        if (row?.Read != true)
        {
            Empty = !OpnReader.Supports(Device) ? $"Dafür braucht die Firewall OPNsense ab Version 24.7 und mindestens Agent {AgentFeatures.OpnManageMinVersion}." : row?.Problem ?? (Online ? "Bastion liest diese Firewall gerade zum ersten Mal." : "Bastion hat diese Firewall noch nicht gelesen. Sobald sie online ist, holt Bastion das nach.");
            if (OpnReader.Supports(Device) && Online) reader.Refresh(id);
        }
        return Page();
    }

    /// <summary>Beschreibung aller Bereiche für opnsense.js. Welche Felder es gibt, steht im Stand der Firewall.</summary>
    public string Definitions => Bastion.Server.Languages.Texts.JsonExact(new
    {
        areas = OpnCatalog.Areas.Select(a => new { key = a.Key, group = a.Group, label = a.Label, hint = a.Hint, right = OpnRights.Of(a.Key), look = a.Look, toggle = a.Toggle, move = a.Order is not null, harmless = a.Harmless }),
    });

    public async Task<IActionResult> OnGetStateAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesViewOpnsense, ct) is { } denied) return denied;
        if (await db.Firewalls.AsNoTracking().FirstOrDefaultAsync(f => f.AgentId == id, ct) is not { } row || OpnState.Parse(row.DataJson) is not { } state) return NotFound();
        var areas = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == id && s.Kind.StartsWith(SystemAreas.FirewallPrefix) && s.Kind != SystemAreas.FirewallHistory).ToDictionaryAsync(s => s.Kind[SystemAreas.FirewallPrefix.Length..], s => AreaRows.Read(s.DataJson).ToList(), ct);
        return new JsonResult(new
        {
            at = row.AtUtc, times = Times(state), version = row.Version, online = Online, problem = row.Problem, areas = OpnView.Areas(state), forms = OpnView.Forms(state), legacy = OpnPlans.LegacyRows(state), snapshot = areas,
            leases = state.LiveRows("leases").Concat(state.LiveRows("leases-kea")), sessions = Guests(state), providers = Providers(state),
            pending = OpnPending.Parse(row.PendingJson) is { } p ? new { p.What, p.By, p.AtUtc, p.UntilUtc, p.State, p.Message } : null,
            backup = CanBackup ? new { off = Device.ConfigBackupOff, count = await db.ConfigBackups.CountAsync(b => b.AgentId == id, ct), at = await db.ConfigBackups.Where(b => b.AgentId == id).MaxAsync(b => (DateTimeOffset?)b.AtUtc, ct) } : null,
            flow = new { on = row.Flow, at = row.FlowUtc, problem = row.FlowProblem, nets = Nets(state, areas) },
        });
    }

    /// <summary>Bereiche, die nach dem letzten ganzen Lesen einzeln abgefragt wurden, mit ihrem eigenen Zeitpunkt.</summary>
    internal static Dictionary<string, DateTimeOffset> Times(OpnState state)
    {
        var found = new Dictionary<string, DateTimeOffset>();
        if (state.Times is not { Count: > 0 } times) return found;
        void Add(string key, params string[] sources) { if (sources.Where(times.ContainsKey).Select(s => times[s]).ToList() is { Count: > 0 } at) found[key] = at.Max(); }
        foreach (var area in OpnCatalog.Areas) Add(area.Key, area.Source);
        Add("legacy", [.. times.Keys.Where(k => k.StartsWith("legacy-", StringComparison.Ordinal))]);
        Add("leases", "leases", "leases-kea");
        Add("sessions", "sessions");
        Add("guests", "sessions", "voucher-servers");
        return found;
    }

    /// <summary>Angemeldete Gäste. Die Antwort der Firewall ist je nach Version eine Liste oder hat „rows“.</summary>
    private static IEnumerable<object> Guests(OpnState state) => state.LiveRows("sessions").Select(r => new
    {
        id = r.GetValueOrDefault("sessionId"), zone = r.GetValueOrDefault("zoneid"), name = r.GetValueOrDefault("userName"), ip = r.GetValueOrDefault("ipAddress"), mac = r.GetValueOrDefault("macAddress"),
        since = double.TryParse(r.GetValueOrDefault("startTime"), System.Globalization.CultureInfo.InvariantCulture, out var at) ? DateTimeOffset.FromUnixTimeSeconds((long)at) : (DateTimeOffset?)null,
        down = OpnState.Number(r.GetValueOrDefault("bytes_out")), up = OpnState.Number(r.GetValueOrDefault("bytes_in")),
    });

    private static List<string> Providers(OpnState state) => state.Live.GetValueOrDefault("voucher-servers") is { ValueKind: JsonValueKind.Array } list ? [.. list.EnumerateArray().Select(p => p.ToString())] : [];

    /// <summary>Schnittstellen für die Verkehrsauswertung. Vorgeschlagen sind die eigenen Netze, nicht die Seite zum Internet.</summary>
    private static object Nets(OpnState state, Dictionary<string, List<Dictionary<string, object>>> areas)
    {
        var out_ = (areas.GetValueOrDefault("gateways") ?? []).Select(g => g.GetValueOrDefault("interface") as string).ToHashSet();
        var inner = (areas.GetValueOrDefault("interfaces") ?? []).Where(i => !out_.Contains(i.GetValueOrDefault("title") as string) && i.GetValueOrDefault("ipv4") is string ip && System.Net.IPAddress.TryParse(ip.Split('/', '\n')[0], out var a) && FlowParser.Inside(a)).Select(i => i.GetValueOrDefault("key") as string).ToHashSet();
        return (state.Part(OpnCatalog.NetFlow.Key)?.Fields?.GetValueOrDefault("capture.interfaces")?.Options ?? []).Where(o => o[0].Length > 0 && !o[0].StartsWith("lo", StringComparison.Ordinal)).Select(o => new { key = o[0], name = o.Length > 1 ? o[1] : o[0], own = inner.Contains(o[0]) });
    }

    /// <summary>Einen Bereich oder alles live lesen.</summary>
    public async Task<IActionResult> OnPostReadAsync(Guid id, string? area, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesViewOpnsense, ct) is { } denied) return denied;
        if (!OpnReader.Supports(Device)) return BadRequest();
        string[]? only = area switch { null or "" => null, "legacy" => [OpnCatalog.Legacy], "leases" => ["leases", "leases-kea"], "guests" => ["sessions", "voucher-servers"], _ => OpnCatalog.Find(area) is { } a ? [a.Source] : null };
        return await reader.ReadAsync(db, id, only, Who, ct) is { } error ? Say(false, error) : Say(true, "Gelesen.");
    }

    public sealed record EditInput(OpnEdit Edit, bool Confirm);
    public async Task<IActionResult> OnPostEditAsync(Guid id, [FromBody] EditInput input, CancellationToken ct)
    {
        if (input?.Edit is not { Area: not null, Verb: not null }) return BadRequest();
        if (await AuthorizeAsync(id, OpnRights.Of(input.Edit.Area), ct) is { } denied) return denied;
        return await LogAsync(await changes.RunAsync(db, Device, s => OpnPlans.For(input.Edit, s), input.Confirm, Who, ct));
    }

    public sealed record FormInput(string Key, Dictionary<string, string> Values, bool Confirm);
    public async Task<IActionResult> OnPostFormAsync(Guid id, [FromBody] FormInput input, CancellationToken ct)
    {
        if (input is not { Key: not null, Values: not null }) return BadRequest();
        if (await AuthorizeAsync(id, OpnRights.OfForm(input.Key), ct) is { } denied) return denied;
        return await LogAsync(await changes.RunAsync(db, Device, s => OpnPlans.ForForm(input.Key, input.Values, s), input.Confirm, Who, ct));
    }

    private async Task<IActionResult> LogAsync(ChangeResult r, string action = "opnsense.change")
    {
        // Wartet sie noch auf ihre Bestätigung, kommt das Ende in einem eigenen Eintrag.
        if (r.What is not null) await audit.WriteAsync(action, Device, r.State == ChangeResult.Waits ? $"{r.What} (noch nicht bestätigt)" : r.What, CancellationToken.None, r.State == ChangeResult.Failed ? r.Message : null);
        return Answer(r);
    }

    /// <summary>Eine Änderung behalten oder zurücknehmen, solange die Frist läuft.</summary>
    public async Task<IActionResult> OnPostDecideAsync(Guid id, bool keep, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.Any.OpnSenseManage, ct) is { } denied) return denied;
        return await LogAsync(await changes.DecideAsync(db, id, keep, Who, ct), "opnsense.guard");
    }

    /// <summary>„Die Firewall hat die Änderung zurückgenommen“ gelesen.</summary>
    public async Task<IActionResult> OnPostDismissAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.Any.OpnSenseManage, ct) is { } denied) return denied;
        if (OpnPending.Parse(await db.Firewalls.Where(f => f.AgentId == id).Select(f => f.PendingJson).FirstOrDefaultAsync(ct)) is { Open: false }) await db.Firewalls.Where(f => f.AgentId == id).ExecuteUpdateAsync(s => s.SetProperty(f => f.PendingJson, (string?)null), ct);
        return Say(true, "");
    }

    /// <summary>Neues Schlüsselpaar für eine WireGuard-Instanz oder ein PSK, von der Firewall erzeugt. Gespeichert ist es erst mit dem Eintrag.</summary>
    public async Task<IActionResult> OnPostKeysAsync(Guid id, bool psk, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.OpnSenseManageVpn, ct) is { } denied) return denied;
        var (parts, problem) = await reader.CallAsync(id, Who, ct, OpnReader.Ask("keys", psk ? new(@"Wireguard\Client", "psk") : new(@"Wireguard\Server", "keyPair")));
        Response.Headers.CacheControl = "no-store";
        if (problem is not null || Data(parts, "keys") is not { } data || data.ValueKind != JsonValueKind.Object) return Say(false, problem ?? "Die Firewall hat keinen Schlüssel erzeugt.");
        string? Text(string key) => data.TryGetProperty(key, out var v) ? v.GetString() : null;
        return new JsonResult(new { ok = true, privkey = Text("privkey"), pubkey = Text("pubkey"), psk = Text("psk") });
    }

    private static JsonElement? Data(IReadOnlyDictionary<string, JsonElement> parts, string key) => parts.TryGetValue(key, out var line) && line.TryGetProperty("data", out var data) ? data : null;
    /// <summary>Fehler aus der Antwort einer Aktion.</summary>
    private static string? Refused(IReadOnlyDictionary<string, JsonElement> parts, string key) => !parts.TryGetValue(key, out var line) ? "Die Firewall hat nicht geantwortet." : line.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True ? null : line.TryGetProperty("error", out var e) && e.GetString() is { Length: > 0 } text ? $"Die Firewall meldet: {text}" : "Die Firewall hat das abgelehnt.";

    // ---- Vorlagen ----
    public sealed record TemplateInput(string Area, string[] Ids, string? Name, Guid? Into);
    /// <summary>Einträge dieser Firewall als Vorlage für andere übernehmen.</summary>
    public async Task<IActionResult> OnPostTemplateAsync(Guid id, [FromBody] TemplateInput input, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.OpnSenseManageTemplates, ct) is { } denied) return denied;
        if (OpnCatalog.Find(input.Area) is not { Look: false } area || await OpnState.LoadAsync(db, id, ct) is not { } state || state.Part(area.Source)?.Fields is not { } fields) return NotFound();
        var items = state.Rows(area).Where(r => input.Ids.Contains(r.GetValueOrDefault(".id"))).Select(r => OpnPlans.ToItem(area, r, fields)).ToList();
        if (items.Count == 0) return Say(false, "Den Eintrag gibt es an der Firewall nicht mehr. Bitte neu laden.");
        var (name, now) = (Validation.Clean(input.Name, 100), time.GetUtcNow());
        var into = input.Into is null ? null : await RunTemplates.FindAsync(db.FirewallTemplates, OpnSamples.Shipped, input.Into, ct);
        if (into is not null) (name, items) = (into.Name, [.. OpnRuns.Items(into.Body) ?? [], .. items]);
        else if (input.Into is not null) return Say(false, RunTemplates.Missing);
        else if (name.Length == 0) return Say(false, "Bitte einen Namen angeben.");
        if (items.Count > OpnPlans.MaxItems) return Say(false, $"Höchstens {OpnPlans.MaxItems} Einträge je Vorlage.");
        if (await RunTemplates.PutAsync(db.FirewallTemplates, OpnSamples.Shipped, input.Into, name, into?.Description ?? "", JsonSerializer.Serialize(items, OpnState.Json), now, Who, ct) is { } problem) return Say(false, problem);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("opnsense.template", Device, $"„{name}“ gespeichert", ct);
        return Say(true, "Gespeichert. Anwenden kannst du sie unter „OPNsense“ in der Seitenleiste.");
    }

    public async Task<IActionResult> OnGetTemplatesAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.OpnSenseManageTemplates, ct) is { } denied) return denied;
        return new JsonResult((await RunTemplates.ListAsync(db.FirewallTemplates, OpnSamples.Shipped, ct)).Select(t => new { t.Id, t.Name }));
    }

    // ---- Gäste ----
    private const int MaxVouchers = 500;

    /// <summary>Gutscheine eines Servers, nach Gruppen.</summary>
    public async Task<IActionResult> OnGetVouchersAsync(Guid id, string provider, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesViewOpnsense, ct) is { } denied) return denied;
        var voucher = new OpnCall(@"CaptivePortal\Voucher", "listVoucherGroups");
        var (parts, problem) = await reader.CallAsync(id, Who, ct, OpnReader.Ask("groups", voucher, [Uri.EscapeDataString(provider)]));
        if (problem is not null) return Say(false, problem);
        var groups = Data(parts, "groups") is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray().Select(g => g.ToString()).Take(100).ToList() : [];
        var (all, trouble) = groups.Count == 0 ? (new Dictionary<string, JsonElement>(), null) : await reader.CallAsync(id, Who, ct, [.. groups.Select((g, i) => OpnReader.Ask($"g{i}", voucher with { Action = "listVouchers" }, [Uri.EscapeDataString(provider), Uri.EscapeDataString(g)]))]);
        if (trouble is not null) return Say(false, trouble);
        static DateTimeOffset? Time(JsonElement v, string key) => v.TryGetProperty(key, out var t) && double.TryParse(t.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var s) && s > 0 ? DateTimeOffset.FromUnixTimeSeconds((long)s) : null;
        return new JsonResult(new
        {
            ok = true, vouchers = groups.SelectMany((g, i) => Data(all, $"g{i}") is { ValueKind: JsonValueKind.Array } rows ? rows.EnumerateArray().Select(v => new
            {
                code = v.TryGetProperty("username", out var u) ? u.ToString() : "", group = g, state = v.TryGetProperty("state", out var s) ? s.ToString() : "", validity = v.TryGetProperty("validity", out var d) ? OpnState.Number(d.ToString()) : 0, start = Time(v, "starttime"), end = Time(v, "endtime"), until = Time(v, "expirytime"),
            }) : []),
        });
    }

    public sealed record VoucherInput(string Provider, string Group, int Count, int Minutes, int Days);
    public async Task<IActionResult> OnPostVouchersAsync(Guid id, [FromBody] VoucherInput input, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.OpnSenseManageGuests, ct) is { } denied) return denied;
        var group = Validation.Clean(input.Group, 60);
        if (group.Length == 0 || group.IndexOfAny(['&', '#', '/', '<', '>', '%', '+']) >= 0) return Say(false, "Bitte gib der Gruppe einen Namen ohne Sonderzeichen.");
        if (input.Count is < 1 or > MaxVouchers || input.Minutes is < 1 or > 60 * 24 * 366 || input.Days is < 0 or > 3660) return Say(false, $"Höchstens {MaxVouchers} Gutscheine auf einmal.");
        var post = new Dictionary<string, string> { ["count"] = input.Count.ToString(), ["validity"] = (input.Minutes * 60).ToString(), ["expirytime"] = (input.Days * 86400).ToString(), ["vouchergroup"] = group };
        var (parts, problem) = await reader.CallAsync(id, Who, CancellationToken.None, OpnReader.Ask("new", new(@"CaptivePortal\Voucher", "generateVouchers"), [Uri.EscapeDataString(input.Provider)], "POST", post));
        problem ??= Refused(parts, "new");
        var made = problem is null && Data(parts, "new") is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray().Select(v => new { code = v.TryGetProperty("username", out var u) ? u.ToString() : "", secret = v.TryGetProperty("password", out var p) ? p.ToString() : null }).Where(v => v.code.Length > 0).ToList() : [];
        if (problem is null && made.Count == 0) problem = "Die Firewall hat keine Gutscheine erzeugt.";
        await audit.WriteAsync("opnsense.action", Device, $"{input.Count} Gutscheine erstellt, Gruppe „{group}“", CancellationToken.None, problem);
        Response.Headers.CacheControl = "no-store";
        return problem is not null ? Say(false, problem) : new JsonResult(new { ok = true, state = ChangeResult.Done, message = $"{made.Count} Gutscheine erstellt.", vouchers = made });
    }

    /// <summary>Gutscheine löschen: eine ganze Gruppe oder nur die abgelaufenen darin. Oder einen einzelnen sofort beenden.</summary>
    public async Task<IActionResult> OnPostVoucherDropAsync(Guid id, string provider, string group, bool expired, string? code, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.OpnSenseManageGuests, ct) is { } denied) return denied;
        var server = Uri.EscapeDataString(provider ?? "");
        var call = code is { Length: > 0 } ? OpnReader.Ask("drop", new(@"CaptivePortal\Voucher", "expireVoucher"), [server], "POST", new Dictionary<string, string> { ["username"] = code })
            : OpnReader.Ask("drop", new(@"CaptivePortal\Voucher", expired ? "dropExpiredVouchers" : "dropVoucherGroup"), [server, Uri.EscapeDataString(group ?? "")], "POST");
        var (parts, problem) = await reader.CallAsync(id, Who, CancellationToken.None, call);
        problem ??= Refused(parts, "drop");
        await audit.WriteAsync("opnsense.action", Device, code is { Length: > 0 } ? "Gutschein beendet" : expired ? $"Abgelaufene Gutscheine der Gruppe „{group}“ gelöscht" : $"Gutscheine der Gruppe „{group}“ gelöscht", CancellationToken.None, problem);
        return Say(problem is null, problem ?? (code is { Length: > 0 } ? "Der Gutschein gilt nicht mehr." : "Gelöscht."));
    }

    /// <summary>Einen Gast abmelden.</summary>
    public async Task<IActionResult> OnPostDisconnectAsync(Guid id, string session, string? name, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.OpnSenseManageGuests, ct) is { } denied) return denied;
        var (parts, problem) = await reader.CallAsync(id, Who, CancellationToken.None, OpnReader.Ask("end", new(@"CaptivePortal\Session", "disconnect"), null, "POST", new Dictionary<string, string> { ["sessionId"] = session }));
        problem ??= Refused(parts, "end");
        await audit.WriteAsync("opnsense.action", Device, $"Gast „{Validation.Clean(name, 60)}“ abgemeldet", CancellationToken.None, problem);
        await reader.ReadAsync(db, id, ["sessions"], Who, CancellationToken.None);
        return Say(problem is null, problem ?? "Abgemeldet.");
    }

    // ---- Sicherungen ----
    private Task<ConfigBackupEntity?> BackupAsync(Guid id, Guid backup, CancellationToken ct) => db.ConfigBackups.AsNoTracking().FirstOrDefaultAsync(b => b.AgentId == id && b.Id == backup, ct);
    private static DateTimeOffset At(ConfigBackupEntity row) => row.ChangedUtc ?? row.AtUtc;
    private static string Named(ConfigBackupEntity row) => $"Stand vom {At(row).ToLocalTime():dd.MM.yyyy, HH:mm}";
    private string? Text(ConfigBackupEntity row) => backups.Reveal(row) is { } data ? Encoding.UTF8.GetString(data) : null;

    /// <summary>Unterschiede zum Stand davor oder zu einem gewählten.</summary>
    public async Task<IActionResult> OnPostCompareAsync(Guid id, Guid backup, Guid? with, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ConfigBackupDownload, ct) is { } denied) return denied;
        if (await BackupAsync(id, backup, ct) is not { } row) return NotFound();
        var other = with is { } w ? await BackupAsync(id, w, ct) : await db.ConfigBackups.AsNoTracking().Where(b => b.AgentId == id && b.AtUtc < row.AtUtc).OrderByDescending(b => b.AtUtc).FirstOrDefaultAsync(ct);
        if (other is { } o && o.AtUtc > row.AtUtc) (row, other) = (o, row);
        if (Text(row) is not { } now || other is not null && Text(other) is null) return Say(false, "Diese Sicherung ist nicht mehr lesbar.");
        await audit.WriteAsync("device.config.download", Device, Named(row) + " angesehen", ct);
        return new JsonResult(new { ok = true, at = At(row), against = other is null ? (DateTimeOffset?)null : At(other), lines = OpnDiff.Of(other is null ? null : Text(other), now).Select(l => new { kind = l.Kind, text = l.Text }) });
    }

    /// <summary>Alle Einstellungen durch eine Sicherung ersetzen. Kommt die Firewall danach nicht zurück, nimmt sie es wieder zurück.</summary>
    public async Task<IActionResult> OnPostRestoreAsync(Guid id, Guid backup, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ConfigBackupRestore, ct) is { } denied) return denied;
        if (!CanManage) return Forbid();
        if (Locked is not null) return Say(false, Locked);
        if (await BackupAsync(id, backup, ct) is not { } row) return NotFound();
        if (backups.Reveal(row) is not { } data) return Say(false, "Diese Sicherung ist nicht mehr lesbar.");
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true)) gzip.Write(data);
        var order = new OpnOrder($"Sicherung zurückgespielt, {Named(row)}", [], [], null, Convert.ToBase64String(packed.ToArray()));
        return await LogAsync(await changes.RunAsync(db, Device, _ => (order, null), false, Who, ct), "opnsense.restore");
    }

    // ---- Verkehr ----
    public async Task<IActionResult> OnGetFlowAsync(Guid id, int hours, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesViewOpnsense, ct) is { } denied) return denied;
        return new JsonResult(await flows.SummaryAsync(db, id, Math.Clamp(hours, 1, 168), ct));
    }

    public async Task<IActionResult> OnPostFlowAsync(Guid id, bool on, string[]? nets, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.OpnSenseManageNetwork, ct) is { } denied) return denied;
        return await LogAsync(await flows.SwitchAsync(db, Device, on, nets ?? [], Who, ct));
    }
}
