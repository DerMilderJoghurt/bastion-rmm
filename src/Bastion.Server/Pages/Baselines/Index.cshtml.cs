using System.Globalization;
using System.Text;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Baselines;
using Bastion.Server.Blocks;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Library;
using Bastion.Server.OwnPackages;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Baselines;

/// <summary>Angaben zu einer Vorgabe. Was beim Ändern fehlt, bleibt, wie es ist.</summary>
public sealed record BaselineInput
{
    /// <summary>Nur beim Ändern.</summary>
    public Guid? Baseline { get; init; }
    public string? Name { get; init; }
    public string? Description { get; init; }
    public string? Block { get; init; }
    public string? Level { get; init; }
    public Dictionary<string, ScriptValue>? Values { get; init; }
    public List<Guid>? Assignments { get; init; }
}

/// <summary>Vorgaben (ab 0.113.0): Einstellungen, die auf Geräten gelten sollen. Gezeichnet wird alles in baselines.js, das auch die Anzeige am Gerät füllt.</summary>
[RequirePermission(Permissions.BaselinesView)]
public sealed class IndexModel(BastionDbContext db, UserAccess userAccess, BaselineService service, ScriptIndex scripts, AgentConnectionTracker tracker, AuditLog audit, OwnUploads uploads, OwnFiles files, TimeProvider time) : PageModel
{
    public bool CanEdit { get; private set; }
    public string Tab { get; private set; } = "list";

    public async Task OnGetAsync(string? tab, CancellationToken ct)
    {
        CanEdit = (await userAccess.GetAsync(ct)).HasGlobal(Permissions.BaselinesEdit);
        if (tab is "report") Tab = tab;
    }

    private const string Gone = "Diese Vorgabe gibt es nicht mehr.";
    private string By => User.FindFirst("bastion:display")?.Value is { Length: > 0 } name ? name : User.Identity?.Name ?? "";
    private string Login => User.Identity?.Name ?? "";
    private static JsonResult Answer(bool ok, string message, Guid? id = null) => new(new { ok, message = Texts.Say(message), id });
    private static JsonResult Denied(string right) => new(new { ok = false, message = Texts.Say($"Dafür fehlt das Recht „{Permissions.LabelOf(right)}“ für alle Kunden.") }) { StatusCode = StatusCodes.Status403Forbidden };
    private static long? Ms(DateTimeOffset? at) => at?.ToUnixTimeMilliseconds();
    private static List<Guid> Ids(string? list) => [.. (list ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => Guid.TryParse(x, out var id) ? id : default).Where(id => id != default).Distinct().Take(1000)];
    /// <summary>Text eines Benutzers, den Bastion nicht übersetzt.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(RawText))]
    internal sealed record Raw(string Text);
    private sealed class RawText : System.Text.Json.Serialization.JsonConverter<Raw>
    {
        public override Raw Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetString() ?? "");
        public override void Write(Utf8JsonWriter writer, Raw value, JsonSerializerOptions options) => writer.WriteStringValue(value.Text);
    }

    private sealed record Seen(Guid Id, string Name, string Type, string Platform, Guid? Customer, string CustomerName, string SiteName);
    private async Task<Dictionary<Guid, Seen>> DevicesAsync(EffectiveAccess access, CancellationToken ct)
        => (await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.BaselinesView).Where(a => a.RemovalRequestedUtc == null)
            .Select(a => new { a.Id, a.Hostname, a.OsPlatform, a.DeviceType, a.DeviceTypeOverride, Site = a.Site!.Name, Customer = (Guid?)a.Site.CustomerId, CustomerName = a.Site.Customer!.Name }).ToListAsync(ct))
            .ToDictionary(a => a.Id, a => new Seen(a.Id, a.Hostname, AgentEntity.TypeOf(a.OsPlatform, a.DeviceType, a.DeviceTypeOverride) ?? "", a.OsPlatform ?? "", a.Customer, a.CustomerName ?? "", a.Site ?? ""));

    // ---------- Lesen ----------

    /// <summary>Alle Vorgaben mit ihrem Stand auf den Geräten, die der Benutzer sehen darf.</summary>
    public async Task<IActionResult> OnGetListAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var (book, devices) = (await BaselineBook.LoadAsync(db, ct), await DevicesAsync(access, ct));
        var states = (await db.BaselineStates.AsNoTracking().Select(s => new { s.AgentId, s.BaselineId, s.State }).ToListAsync(ct)).ToDictionary(s => (s.AgentId, s.BaselineId), s => s.State);
        var targets = (await AssignmentTargets.LoadAsync(db, ct)).ToDictionary(t => t.Id);
        return new JsonResult(new
        {
            ok = true, edit = access.HasGlobal(Permissions.BaselinesEdit),
            rows = book.All.Values.OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase).Select(b =>
            {
                var block = BlockCatalog.Find(b.Block);
                var mine = book.Hits.Where(h => devices.ContainsKey(h.Key)).SelectMany(h => h.Value.Where(x => x.Baseline.Id == b.Id).Select(x => (Agent: h.Key, x.By))).ToList();
                var counts = mine.Where(m => m.By is null).CountBy(m => states.GetValueOrDefault((m.Agent, b.Id)) ?? BaselineStateEntity.Waiting).ToDictionary();
                return new
                {
                    b.Id, name = new Raw(b.Name), description = new Raw(b.Description), b.Block, blockLabel = Texts.Say(block?.Label ?? "Unbekannt"), group = Texts.Say(block?.Group ?? ""), icon = block?.Icon ?? "", b.Level, levelText = Texts.Say(BaselineService.LevelText(b.Level)),
                    assignments = b.Rules.Where(targets.ContainsKey).Select(r => new { id = r, name = new Raw(targets[r].Name), href = targets[r].Href, active = targets[r].Active }), devices = mine.Count, beaten = mine.Count(m => m.By is not null),
                    right = counts.GetValueOrDefault(BaselineStateEntity.Ok), differs = counts.GetValueOrDefault(BaselineStateEntity.Differs), failed = counts.GetValueOrDefault(BaselineStateEntity.Failed), waiting = counts.GetValueOrDefault(BaselineStateEntity.Waiting),
                    updated = Ms(b.UpdatedUtc), updatedBy = new Raw(b.UpdatedBy), change = access.HasGlobal(Permissions.BaselinesEdit) && block is not null && access.HasGlobal(block.Right),
                };
            }),
        });
    }

    /// <summary>Was es zum Vorgeben gibt, mit den Eingaben dazu, und welche Zuweisungen zur Wahl stehen.</summary>
    public async Task<IActionResult> OnGetChoicesAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        return new JsonResult(new
        {
            ok = true,
            blocks = BlockCatalog.All.Where(b => b.Holds).Select(b => new { b.Key, label = Texts.Say(b.Label), text = Texts.Say(b.Text), group = Texts.Say(b.Group), b.Icon, b.Platforms, b.Disturbs, b.Adds, allowed = access.HasGlobal(b.Right), needs = Texts.Say(Permissions.LabelOf(b.Right)), ask = BlockCatalog.Asking(b, mode: false) }),
            targets = (await AssignmentTargets.LoadAsync(db, ct)).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).Select(t => new { t.Id, name = new Raw(t.Name), t.Href, t.Active }),
        });
    }

    /// <summary>Eine Vorgabe mit ihren Werten und jedem Gerät, für das sie gilt.</summary>
    public async Task<IActionResult> OnGetOneAsync(Guid id, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var (book, devices) = (await BaselineBook.LoadAsync(db, ct), await DevicesAsync(access, ct));
        if (!book.All.TryGetValue(id, out var b)) return Answer(false, Gone);
        var states = await db.BaselineStates.AsNoTracking().Where(s => s.BaselineId == id).ToDictionaryAsync(s => s.AgentId, ct);
        return new JsonResult(new
        {
            ok = true, form = new { baseline = b.Id, name = new Raw(b.Name), description = new Raw(b.Description), b.Block, b.Level, values = ScriptIndex.Mask(BlockCatalog.Find(b.Block)?.Script.Definition, BaselineService.Values(b)), assignments = b.Rules },
            devices = book.Hits.Where(h => devices.ContainsKey(h.Key)).Select(h => (Device: devices[h.Key], Hit: h.Value.FirstOrDefault(x => x.Baseline.Id == id))).Where(x => x.Hit is not null).OrderBy(x => x.Device.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(x => new { id = x.Device.Id, name = new Raw(x.Device.Name), customer = new Raw(x.Device.CustomerName), site = new Raw(x.Device.SiteName), type = x.Device.Type, online = tracker.IsConnected(x.Device.Id), status = Of(states.GetValueOrDefault(x.Device.Id), x.Hit!) }),
        });
    }

    private static object Of(BaselineStateEntity? s, BaselineHit hit) => hit.By is { } by
        ? new { state = "beaten", text = Texts.Say("Überstimmt"), message = new Raw($"{Texts.Say("Hier gilt stattdessen")} „{by.Name}“"), rows = Array.Empty<object>(), at = (long?)null, since = (long?)null, by = (Raw?)new Raw(by.Name) }
        : new { state = s?.State ?? BaselineStateEntity.Waiting, text = Texts.Say(BaselineService.StateText(s?.State ?? BaselineStateEntity.Waiting)), message = new Raw(Texts.Say(s?.Message ?? "")), rows = s is null ? [] : BaselineService.Rows(s).Select(r => (object)new { name = new Raw(Texts.Say(r.Name)), state = r.State, text = new Raw(Texts.Say(r.Text)) }).ToArray(), at = Ms(s?.CheckedUtc), since = Ms(s?.SinceUtc), by = (Raw?)null };

    /// <summary>Alle Vorgaben an einem Gerät, samt denen, die eine andere überstimmt, und denen, die Bastion noch zurückstellt.</summary>
    public async Task<IActionResult> OnGetDeviceAsync(Guid device, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!(await DevicesAsync(access, ct)).ContainsKey(device)) return Answer(false, "Dieses Gerät gibt es nicht mehr.");
        var book = await BaselineBook.LoadAsync(db, ct);
        var (hits, states) = (book.Hits.GetValueOrDefault(device) ?? [], await db.BaselineStates.AsNoTracking().Where(s => s.AgentId == device).ToDictionaryAsync(s => s.BaselineId, ct));
        return new JsonResult(new
        {
            ok = true, check = access.HasGlobal(Permissions.BaselinesEdit),
            rows = hits.Select(h => new { id = h.Baseline.Id, name = new Raw(h.Baseline.Name), kind = Texts.Say(BlockCatalog.Find(h.Baseline.Block)!.Label), level = h.Baseline.Level, levelText = Texts.Say(BaselineService.LevelText(h.Baseline.Level)), assignment = new Raw(h.Target.Name), href = h.Target.Href, priority = h.Target.Priority, status = Of(states.GetValueOrDefault(h.Baseline.Id), h) }),
            leaving = states.Values.Where(s => s.Applied && !hits.Any(h => h.By is null && h.Baseline.Id == s.BaselineId)).Select(s => new { id = s.BaselineId, name = new Raw(book.All.GetValueOrDefault(s.BaselineId)?.Name ?? Texts.Say(BlockCatalog.Find(s.Block)?.Label ?? "")), message = s.State == BaselineStateEntity.Failed ? Texts.Say(s.Message) : "" }),
        });
    }

    private sealed record Line(Guid Agent, string Device, Guid? CustomerId, string Customer, string Site, Guid Baseline, string Name, string Kind, string Level, string State, string Message, DateTimeOffset? Checked, DateTimeOffset? Since);

    private async Task<List<Line>> LinesAsync(Guid? customer, CancellationToken ct)
    {
        var (book, devices) = (await BaselineBook.LoadAsync(db, ct), await DevicesAsync(await userAccess.GetAsync(ct), ct));
        var states = await db.BaselineStates.AsNoTracking().ToDictionaryAsync(s => (s.AgentId, s.BaselineId), ct);
        return [.. book.Hits.Where(h => devices.TryGetValue(h.Key, out var d) && (customer is null || d.Customer == customer)).SelectMany(h => h.Value.Where(x => x.By is null).Select(x =>
        {
            var (d, s) = (devices[h.Key], states.GetValueOrDefault((h.Key, x.Baseline.Id)));
            return new Line(d.Id, d.Name, d.Customer, d.CustomerName, d.SiteName, x.Baseline.Id, x.Baseline.Name, BlockCatalog.Find(x.Baseline.Block)!.Label, x.Baseline.Level, s?.State ?? BaselineStateEntity.Waiting, s?.Message ?? "", s?.CheckedUtc, s?.SinceUtc);
        })).OrderBy(l => l.Customer, StringComparer.CurrentCultureIgnoreCase).ThenBy(l => l.Device, StringComparer.CurrentCultureIgnoreCase).ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Sollzustand je Kunde: wie viele Vorgaben stimmen, dazu jede Abweichung.</summary>
    public async Task<IActionResult> OnGetReportAsync(Guid? customer, CancellationToken ct)
    {
        var lines = await LinesAsync(customer, ct);
        return new JsonResult(new
        {
            ok = true,
            customers = lines.GroupBy(l => (l.CustomerId, l.Customer)).Select(g => new
            {
                id = g.Key.CustomerId, name = new Raw(g.Key.Customer), devices = g.Select(l => l.Agent).Distinct().Count(), total = g.Count(), right = g.Count(l => l.State == BaselineStateEntity.Ok), differs = g.Count(l => l.State == BaselineStateEntity.Differs),
                failed = g.Count(l => l.State == BaselineStateEntity.Failed), waiting = g.Count(l => l.State == BaselineStateEntity.Waiting), percent = g.Count(l => l.State != BaselineStateEntity.Waiting) is > 0 and var known ? 100 * g.Count(l => l.State == BaselineStateEntity.Ok) / known : (int?)null,
            }),
            rows = lines.Where(l => l.State is BaselineStateEntity.Differs or BaselineStateEntity.Failed).Take(5000).Select(l => new { device = l.Agent, name = new Raw(l.Device), customer = new Raw(l.Customer), site = new Raw(l.Site), baseline = l.Baseline, baselineName = new Raw(l.Name), state = l.State, stateText = Texts.Say(BaselineService.StateText(l.State)), message = Texts.Say(l.Message), since = Ms(l.Since), at = Ms(l.Checked) }),
        });
    }

    /// <summary>Der ganze Sollzustand als Tabelle zum Speichern.</summary>
    public async Task<IActionResult> OnGetReportFileAsync(Guid? customer, CancellationToken ct)
    {
        var text = new StringBuilder();
        void Row(params string[] cells) => text.AppendJoin(';', cells.Select(Csv.Cell)).Append("\r\n");
        Row([.. new[] { "Kunde", "Standort", "Gerät", "Name der Vorgabe", "Art", "Stufe", "Stand", "Meldung", "Geprüft" }.Select(h => Texts.Say(h))]);
        foreach (var l in await LinesAsync(customer, ct)) Row(l.Customer, l.Site, l.Device, l.Name, Texts.Say(l.Kind), Texts.Say(BaselineService.LevelText(l.Level)), Texts.Say(BaselineService.StateText(l.State)), Texts.Say(l.Message), l.Checked?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "");
        return File(Csv.Bytes(text), "text/csv", $"{Texts.Say("Sollzustand")} {time.GetUtcNow().ToLocalTime():yyyy-MM-dd}.csv");
    }

    // ---------- Ändern ----------

    private async Task<(BaselineEntity? Baseline, JsonResult? Problem)> MayAsync(BaselineEntity? b, string? key, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasGlobal(Permissions.BaselinesEdit)) return (null, Denied(Permissions.BaselinesEdit));
        if (BlockCatalog.Find(key) is { } block && !access.HasGlobal(block.Right)) return (null, Denied(block.Right));
        return (b, null);
    }

    /// <summary>Legt eine Vorgabe an oder ändert sie.</summary>
    public async Task<IActionResult> OnPostSaveAsync([FromBody] BaselineInput input, CancellationToken ct)
    {
        var before = input.Baseline is { } id ? await db.Baselines.FirstOrDefaultAsync(b => b.Id == id, ct) : null;
        if (input.Baseline is not null && before is null) return Answer(false, Gone);
        var key = before?.Block ?? input.Block;
        if ((await MayAsync(before, key, ct)).Problem is { } denied) return denied;
        if (BlockCatalog.Find(key) is not { Holds: true } block) return Answer(false, "Bitte wählen, was vorgegeben werden soll.");
        var now = time.GetUtcNow();
        var b = before ?? new BaselineEntity { Id = Guid.CreateVersion7(), Block = block.Key, CreatedUtc = now, CreatedBy = By };
        var (name, level) = ((input.Name ?? b.Name).Trim(), input.Level ?? b.Level);
        if (name.Length is 0 or > 100) return Answer(false, "Bitte einen Namen mit höchstens 100 Zeichen angeben.");
        if ((input.Description ?? "").Length > 1000) return Answer(false, "Die Beschreibung ist zu lang.");
        if (level is not (BaselineEntity.Off or BaselineEntity.Report or BaselineEntity.Enforce)) return Answer(false, "Diese Stufe gibt es nicht.");
        if (await db.Baselines.AnyAsync(x => x.Id != b.Id && x.Name.ToLower() == name.ToLower(), ct)) return Answer(false, "Eine Vorgabe mit diesem Namen gibt es schon.");
        var values = b.ValuesJson;
        if (before is null || input.Values is not null)
        {
            var (clean, problem) = scripts.Clean(block.Script, input.Values, before is null ? null : BaselineService.Values(before));
            if (problem is not null) return Answer(false, problem);
            // Womit ein Job ihn startet, entscheidet hier die Stufe.
            clean.Remove(BlockModes.Input);
            values = JsonSerializer.Serialize(clean, JsonSerializerOptions.Web);
        }
        var rules = b.Rules;
        if (input.Assignments is not null)
        {
            var known = (await AssignmentTargets.LoadAsync(db, ct)).Select(t => t.Id).ToHashSet();
            if (input.Assignments.Exists(r => !known.Contains(r) && !b.Rules.Contains(r))) return Answer(false, "Diese Zuweisung gibt es nicht.");
            rules = [.. input.Assignments.Where(known.Contains).Distinct()];
        }
        var said = new List<string>();
        if (before is not null)
        {
            if (b.Name != name) said.Add($"Name: {b.Name} → {name}");
            if (b.Level != level) said.Add($"Stufe: {BaselineService.LevelText(b.Level)} → {BaselineService.LevelText(level)}");
            if (b.ValuesJson != values) said.Add("Werte geändert");
            if (!b.Rules.Order().SequenceEqual(rules.Order())) said.Add($"{rules.Count} Zuweisungen");
        }
        if (b.ValuesJson != values) b.Revision++;
        (b.Name, b.Description, b.Level, b.ValuesJson, b.Rules, b.UpdatedUtc, b.UpdatedBy) = (name, (input.Description ?? b.Description).Trim(), level, values, rules, now, By);
        if (before is null) db.Baselines.Add(b);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("baseline.save", new AuditTarget("baseline", b.Name) { Id = b.Id }, before is null ? $"angelegt, {block.Label}, {BaselineService.LevelText(level)}" : said.Count == 0 ? "Einzelheiten geändert" : string.Join(", ", said), ct);
        service.Wake();
        return Answer(true, before is null ? "Vorgabe angelegt." : "Vorgabe gespeichert.", b.Id);
    }

    /// <summary>Ändert die Stufe: off = aus, report = nur melden, enforce = durchsetzen.</summary>
    public async Task<IActionResult> OnPostLevelAsync(string? ids, string? level, CancellationToken ct)
    {
        if (level is not (BaselineEntity.Off or BaselineEntity.Report or BaselineEntity.Enforce)) return Answer(false, "Diese Stufe gibt es nicht.");
        var wanted = Ids(ids);
        var list = await db.Baselines.Where(b => wanted.Contains(b.Id)).ToListAsync(ct);
        if (list.Count == 0) return Answer(false, Gone);
        foreach (var b in list) if ((await MayAsync(b, b.Block, ct)).Problem is { } denied) return denied;
        foreach (var b in list) (b.Level, b.UpdatedUtc, b.UpdatedBy) = (level, time.GetUtcNow(), By);
        await db.SaveChangesAsync(ct);
        foreach (var b in list) await audit.WriteAsync("baseline.save", new AuditTarget("baseline", b.Name) { Id = b.Id }, $"Stufe: {BaselineService.LevelText(level)}", ct);
        service.Wake();
        return Answer(true, level == BaselineEntity.Off ? "Ausgeschaltet. Bastion stellt zurück, was es geändert hat." : "Stufe geändert.");
    }

    /// <summary>Löscht Vorgaben. Was Bastion auf Geräten geändert hat, stellt es danach zurück.</summary>
    public async Task<IActionResult> OnPostDeleteAsync(string? ids, CancellationToken ct)
    {
        var wanted = Ids(ids);
        var list = await db.Baselines.Where(b => wanted.Contains(b.Id)).ToListAsync(ct);
        if (list.Count == 0) return Answer(false, Gone);
        foreach (var b in list) if ((await MayAsync(b, b.Block, ct)).Problem is { } denied) return denied;
        db.Baselines.RemoveRange(list);
        await db.SaveChangesAsync(ct);
        foreach (var b in list) await audit.WriteAsync("baseline.delete", new AuditTarget("baseline", b.Name) { Id = b.Id }, BlockCatalog.Find(b.Block)?.Label ?? "", ct);
        service.Wake();
        return Answer(true, list.Count == 1 ? "Vorgabe gelöscht. Bastion stellt zurück, was es geändert hat." : $"{list.Count} Vorgaben gelöscht. Bastion stellt zurück, was es geändert hat.");
    }

    /// <summary>Sieht sofort nach, statt auf den nächsten Durchgang zu warten.</summary>
    /// <param name="ids">Vorgaben, leer = alle am Gerät.</param>
    /// <param name="device">Nur auf diesem Gerät.</param>
    public async Task<IActionResult> OnPostCheckAsync(string? ids, Guid? device, CancellationToken ct)
    {
        if ((await MayAsync(null, null, ct)).Problem is { } denied) return denied;
        var (book, wanted) = (await BaselineBook.LoadAsync(db, ct), Ids(ids));
        var list = book.Hits.Where(h => device is null || h.Key == device).SelectMany(h => h.Value.Where(x => x.By is null && (wanted.Count == 0 || wanted.Contains(x.Baseline.Id))).Select(x => (h.Key, x.Baseline.Id))).ToList();
        if (list.Count == 0) return Answer(false, "Hier gilt keine Vorgabe.");
        service.Check(list);
        return Answer(true, "Bastion sieht nach. Das Ergebnis steht gleich hier.");
    }

    // ---------- Dateien zum Verteilen ----------

    private async Task<bool> FilesAsync(CancellationToken ct) => (await userAccess.GetAsync(ct)).HasAny(Permissions.BlocksFiles);

    /// <summary>Beginnt einen Upload für „Dateien verteilen“. Danach kommt die Datei in Stücken.</summary>
    public async Task<IActionResult> OnPostUploadAsync(string? name, long size, CancellationToken ct)
    {
        if (!await FilesAsync(ct)) return Denied(Permissions.BlocksFiles);
        if (OwnPackageRules.FileName(name) is var clean && (string.IsNullOrEmpty(clean) || clean != name)) return Answer(false, "Dieser Dateiname geht nicht.");
        var (problem, upload) = await uploads.StartAsync(db, Login, name, size, false, null, ct);
        return problem is not null ? Answer(false, problem) : new JsonResult(new { ok = true, upload = upload!.Id, piece = OwnUploads.Piece });
    }

    /// <summary>Nimmt das nächste Stück an. Nach dem letzten kommt die Zeile zurück, die in „dateien“ gehört.</summary>
    /// <param name="offset">So viele Bytes sind schon da.</param>
    public async Task<IActionResult> OnPostPieceAsync([FromQuery] Guid upload, [FromQuery] long offset, CancellationToken ct)
    {
        if (!await FilesAsync(ct)) return Denied(Permissions.BlocksFiles);
        if (uploads.Find(upload, Login) is not { } u) return Answer(false, "Dieser Upload ist abgelaufen. Lade die Datei bitte noch einmal hoch.");
        if (HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = OwnUploads.Piece + 1024;
        if (await uploads.AppendAsync(u, offset, Request.Body, ct) is { } problem) return Answer(false, problem);
        if (u.Done < u.Size) return new JsonResult(new { ok = true, done = u.Done });
        var sha = u.Sha256!;
        if (await db.BlockFiles.FirstOrDefaultAsync(f => f.Sha256 == sha, ct) is { } known) known.CreatedUtc = time.GetUtcNow();
        else db.BlockFiles.Add(new() { Sha256 = sha, Name = u.Name, Size = u.Size, CreatedUtc = time.GetUtcNow(), CreatedBy = By });
        await files.AddAsync(db, u.Path, sha, u.Size, null, ct);
        await db.SaveChangesAsync(ct);
        uploads.Drop(u);
        await audit.WriteAsync("block.file", new AuditTarget("file", u.Name), OwnFiles.Size(u.Size), ct);
        return new JsonResult(new { ok = true, done = u.Size, line = new Raw($"{sha};{u.Size};{u.Name}") });
    }
}
