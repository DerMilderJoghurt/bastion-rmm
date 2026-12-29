using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Assignments;
using Bastion.Server.Checks;
using Bastion.Server.Data;
using Bastion.Server.Discovery;
using Bastion.Server.Firewalls;
using Bastion.Server.Languages;
using Bastion.Server.NetworkDevices;
using Bastion.Server.NetworkDevices.MikroTik;
using Bastion.Server.Recent;
using Bastion.Server.Users;
using Bastion.Server.Workflows;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Community;

// Der genaue Stand hier: um eigene Anpassungen zu erkennen und um zur vorigen Fassung zurückzugehen. Er verlässt dieses Bastion nie.
public sealed partial class ShareStore
{
    /// <summary>Der Stand hier. Was unter „$local“ steht, zählt nicht als Anpassung: ein oder aus, Ziele, Nummer der Fassung.</summary>
    /// <returns>null = gibt es hier nicht (mehr).</returns>
    public async Task<JsonObject?> RawAsync(string kind, string local, CancellationToken ct)
    {
        var id = Id(local);
        JsonObject? Of<T>(T? row, Func<T, object> rest, Func<T, object>? here = null) where T : class
        {
            if (row is null) return null;
            var json = Json(rest(row));
            if (here is not null) json[LocalKey] = Json(here(row));
            return json;
        }
        switch (kind)
        {
            case ShareKinds.Script: return Of(await db.Scripts.AsNoTracking().Include(s => s.Current).FirstOrDefaultAsync(s => s.Id == id, ct), s => new { definition = JsonNode.Parse(s.Current!.DefinitionJson) }, s => new { version = s.CurrentId });
            case ShareKinds.Workflow: return Of(await db.Workflows.AsNoTracking().FirstOrDefaultAsync(w => w.Id == id, ct), w => new { definition = JsonNode.Parse(w.DefinitionJson), w.Description, w.Tags, w.Minutes }, w => new { w.Number });
            case ShareKinds.Job:
                return Of(await db.Jobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id, ct), j => Without(j, "id", "name", "enabled", "rules", "devices", "createdUtc", "createdBy", "updatedUtc", "updatedBy", "userId", "planUtc", "cancelledUtc", "cancelledBy"), j => new { j.Enabled });
            case ShareKinds.CheckPackage:
            {
                if (await db.CheckPackages.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) is not { } p) return null;
                var s = CheckPackageStore.Read(p, await db.Checks.AsNoTracking().Where(c => c.PackageId == id).ToListAsync(ct));
                return Json(new { s.Description, s.Branches, s.Else, s.Checks, s.SkipGlobals });
            }
            case ShareKinds.Assignment:
            {
                if (await db.AssignmentRules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct) is not { } r) return null;
                var s = assignments.Read(r);
                return Json(new { s.Priority, s.Type, s.Rules, s.Else, s.SkipGlobals });
            }
            case ShareKinds.Snmp: return Of(await db.SnmpTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct), t => new { t.Category, t.Maker, t.DeviceClass, t.Description, t.Version, t.Port, t.TimeoutMs, t.Retries, items = JsonNode.Parse(t.ItemsJson) });
            case ShareKinds.Command: return Of(await db.AiCommands.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct), c => new { c.Description, c.WindowsShell, c.WindowsScript, c.LinuxScript, c.MacScript, c.Changes, c.Seconds });
            case ShareKinds.OpnSense: return Of(await RunTemplates.FindAsync(db.FirewallTemplates, OpnSamples.Shipped, id, ct), t => new { t.Description, t.Body });
            case ShareKinds.MikroTik: return Of(await RunTemplates.FindAsync(db.MikroTikTemplates, RosSamples.Shipped, id, ct), t => new { t.Description, t.Body });
            case ShareKinds.Programs: return Of(await db.PackageConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct), c => Without(c, "id", "name", "enabled", "rules", "createdUtc", "createdBy", "updatedUtc", "updatedBy"));
            case ShareKinds.Patch: return Of(await db.PatchPolicies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct), c => Without(c, "id", "name", "enabled", "rules", "createdUtc", "createdBy", "updatedUtc", "updatedBy"));
            case ShareKinds.Fields:
                return await db.CustomFieldCategories.AnyAsync(c => c.Id == id, ct)
                    ? Json(new { fields = (await db.CustomFields.AsNoTracking().Where(f => f.CategoryId == id).OrderBy(f => f.TechName).ToListAsync(ct)).Select(f => new { f.Id, f.TechName, f.Description, f.Targets, f.InheritTo, f.Mask, f.Options, f.OptionColors, f.Multiple, f.Required, f.DefaultValue }) }) : null;
            case ShareKinds.Language: return languages.Uploaded(local) is { } file ? Json(file) : null;
            case ShareKinds.View:
            {
                if (local.Split('|', 4) is not [var owner, var area, var scope, var name] || await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == Id(owner), ct) is not { } user) return null;
                if (area == Columns) return user.DeviceColumnsJson is { Length: > 0 } columns ? new() { ["columns"] = JsonNode.Parse(columns) } : null;
                return DeviceViews.Parse(ViewsOf(user, area)).Find(v => v.Name == name && v.Scope == scope) is { } view ? new() { ["state"] = JsonNode.Parse(view.State.GetRawText()) } : null;
            }
            case ShareKinds.Message: return await db.Templates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id && t.Kind == MessageTexts.Kind, ct) is { } text ? JsonNode.Parse(text.Json)!.AsObject() : null;
            case ShareKinds.Network: return Json(new { kinds = NetworkDeviceKinds.All.Select(k => new { k.Key, k.Label, k.Symbol, k.Color, k.Active }), ports = await ScanPorts.LoadAsync(db, ct) });
            default: return null;
        }
    }

    private static JsonObject Without<T>(T row, params string[] keys)
    {
        var json = Json(row!);
        foreach (var key in keys) json.Remove(key);
        return json;
    }

    /// <summary>Prüfsumme des Stands hier, ohne das, was hier eingestellt werden darf.</summary>
    public static string MarkOf(JsonObject? raw)
    {
        if (raw is null) return "";
        var copy = raw.DeepClone().AsObject();
        copy.Remove(LocalKey);
        return ShareEntry.HashOf(copy.ToJsonString());
    }

    /// <summary>Der Name hier, null = gibt es nicht mehr.</summary>
    public async Task<string?> NameAsync(string kind, string local, CancellationToken ct)
    {
        var id = Id(local);
        return kind switch
        {
            ShareKinds.Script => await db.Scripts.Where(x => x.Id == id).Select(x => x.Name).FirstOrDefaultAsync(ct),
            ShareKinds.Workflow => await db.Workflows.Where(x => x.Id == id).Select(x => x.Name).FirstOrDefaultAsync(ct),
            ShareKinds.Job => await db.Jobs.Where(x => x.Id == id).Select(x => x.Name).FirstOrDefaultAsync(ct),
            ShareKinds.CheckPackage => await db.CheckPackages.Where(x => x.Id == id).Select(x => x.Name).FirstOrDefaultAsync(ct),
            ShareKinds.Assignment => await db.AssignmentRules.Where(x => x.Id == id).Select(x => x.Name).FirstOrDefaultAsync(ct),
            ShareKinds.Snmp => await db.SnmpTemplates.Where(x => x.Id == id).Select(x => x.Name).FirstOrDefaultAsync(ct),
            ShareKinds.Command => await db.AiCommands.Where(x => x.Id == id).Select(x => x.Name).FirstOrDefaultAsync(ct),
            ShareKinds.OpnSense => (await RunTemplates.FindAsync(db.FirewallTemplates, OpnSamples.Shipped, id, ct))?.Name,
            ShareKinds.MikroTik => (await RunTemplates.FindAsync(db.MikroTikTemplates, RosSamples.Shipped, id, ct))?.Name,
            ShareKinds.Programs => await db.PackageConfigs.Where(x => x.Id == id).Select(x => x.Name).FirstOrDefaultAsync(ct),
            ShareKinds.Patch => await db.PatchPolicies.Where(x => x.Id == id).Select(x => x.Name).FirstOrDefaultAsync(ct),
            ShareKinds.Fields => await db.CustomFieldCategories.Where(x => x.Id == id).Select(x => x.Name).FirstOrDefaultAsync(ct),
            ShareKinds.Language => languages.Uploaded(local)?.Name,
            ShareKinds.View => await RawAsync(kind, local, ct) is null ? null : local.Split('|', 4) is [_, Columns, ..] ? Texts.Say(Views[Columns]) : local.Split('|', 4)[3],
            ShareKinds.Message => await db.Templates.Where(x => x.Id == id && x.Kind == MessageTexts.Kind).Select(x => x.Name).FirstOrDefaultAsync(ct),
            ShareKinds.Network => "Netzwerkerkennung",
            _ => null,
        };
    }

    /// <summary>Holt einen früheren Stand zurück. Ziele und Namen bleiben, wie sie jetzt sind.</summary>
    /// <exception cref="ShareException">Wenn es nicht geht.</exception>
    public async Task BackAsync(string kind, string local, JsonObject raw, List<string> notes, CancellationToken ct)
    {
        var (id, now, access) = (Id(local), time.GetUtcNow(), await userAccess.GetAsync(ct));
        try
        {
            switch (kind)
            {
                case ShareKinds.Script:
                    if (await library.RestoreAsync(id, Id(raw[LocalKey]?["version"]?.ToString() ?? ""), ct) is { } problem) throw new ShareException(problem);
                    break;
                case ShareKinds.Workflow:
                {
                    var w = await db.Workflows.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw Gone();
                    var d = WorkflowDefinition.Parse(raw["definition"]!.ToJsonString());
                    await workflows.SaveAsync(id, new(w.Name, raw["description"]?.ToString(), Strings(raw["tags"]), raw["minutes"]?.GetValue<int>() ?? 0, d, Note: "Zurück zur vorigen Fassung"), access, userAccess.UserId, By, w.Origin, ct, WorkflowDefinition.Parse(raw["definition"]!.ToJsonString()));
                    notes.Add($"„{w.Name}“ ist ausgeschaltet. Sieh ihn an und schalte ihn wieder ein.");
                    break;
                }
                case ShareKinds.Job:
                {
                    var j = await db.Jobs.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw Gone();
                    Fill(j, raw);
                    (j.Enabled, j.PlanUtc, j.UpdatedUtc, j.UpdatedBy) = (raw[LocalKey]?["enabled"]?.GetValue<bool>() == true && j.Rules.Count + j.Devices.Count > 0, now, now, By);
                    await db.SaveChangesAsync(ct);
                    await jobs.ChangedAsync(db);
                    break;
                }
                case ShareKinds.CheckPackage:
                {
                    var p = await db.CheckPackages.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw Gone();
                    var have = (await db.Checks.AsNoTracking().Where(c => c.PackageId == id).Select(c => c.Id).ToListAsync(ct)).ToHashSet();
                    // Ein Check, den es nicht mehr gibt, entsteht neu, ohne seinen Verlauf.
                    var list = Read<List<CheckService.Input>>(raw["checks"])!.Select(c => c.Id is { } x && have.Contains(x) ? c : c with { Id = null }).ToList();
                    var now0 = CheckPackageStore.Read(p, []);
                    if (await checkPackages.SaveAsync(p, now0 with { Description = raw["description"]?.ToString(), Branches = Read<List<CheckPackageState.Block>>(raw["branches"]), Else = Guid.TryParse(raw["else"]?.ToString(), out var other) ? other : null, Checks = list, SkipGlobals = raw["skipGlobals"]?.GetValue<bool>() ?? false }, By, ct) is { } wrong) throw new ShareException(wrong);
                    break;
                }
                case ShareKinds.Assignment:
                {
                    var r = await db.AssignmentRules.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw Gone();
                    var state = assignments.Read(r) with { Priority = raw["priority"]!.GetValue<int>(), Type = raw["type"]?.ToString(), Rules = Read<List<AssignmentState.Rule>>(raw["rules"]), Else = Read<AssignmentState.Other>(raw["else"]), SkipGlobals = raw["skipGlobals"]?.GetValue<bool>() ?? false };
                    var (clean, why) = await assignments.CheckAsync(id, state, By, ct);
                    if (clean is null || (why = await assignments.SaveAsync(r, clean, access, By, ct, "Zurück zur vorigen Fassung")) is not null) throw new ShareException(why!);
                    break;
                }
                case ShareKinds.Snmp:
                {
                    var t = await db.SnmpTemplates.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw Gone();
                    Fill(t, raw);
                    (t.ItemsJson, t.UpdatedUtc, t.UpdatedBy) = (raw["items"]!.ToJsonString(), now, By);
                    await db.SaveChangesAsync(ct);
                    await snmp.LoadAsync(db, ct);
                    break;
                }
                case ShareKinds.Command:
                {
                    var c = await db.AiCommands.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw Gone();
                    Fill(c, raw);
                    (c.AiAllowed, c.UpdatedUtc, c.UpdatedBy) = (false, now, By);
                    await db.SaveChangesAsync(ct);
                    break;
                }
                case ShareKinds.OpnSense: Say(await RunTemplates.PutAsync(db.FirewallTemplates, OpnSamples.Shipped, id, (await RunTemplates.FindAsync(db.FirewallTemplates, OpnSamples.Shipped, id, ct) ?? throw Gone()).Name, raw["description"]!.ToString(), raw["body"]!.ToString(), now, By, ct)); await db.SaveChangesAsync(ct); break;
                case ShareKinds.MikroTik: Say(await RunTemplates.PutAsync(db.MikroTikTemplates, RosSamples.Shipped, id, (await RunTemplates.FindAsync(db.MikroTikTemplates, RosSamples.Shipped, id, ct) ?? throw Gone()).Name, raw["description"]!.ToString(), raw["body"]!.ToString(), now, By, ct)); await db.SaveChangesAsync(ct); break;
                case ShareKinds.Programs:
                {
                    var c = await db.PackageConfigs.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw Gone();
                    Fill(c, raw);
                    (c.UpdatedUtc, c.UpdatedBy) = (now, By);
                    await db.SaveChangesAsync(ct);
                    await packages.ChangedAsync(db);
                    break;
                }
                case ShareKinds.Patch:
                {
                    var c = await db.PatchPolicies.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw Gone();
                    Fill(c, raw);
                    (c.UpdatedUtc, c.UpdatedBy) = (now, By);
                    await db.SaveChangesAsync(ct);
                    await patching.ChangedAsync(db);
                    break;
                }
                case ShareKinds.Fields:
                {
                    // Einträge und Ziele bleiben, damit kein gespeicherter Wert verloren geht.
                    foreach (var f in raw["fields"]!.AsArray())
                        if (await db.CustomFields.FirstOrDefaultAsync(x => x.Id == Id(f!["id"]!.ToString()), ct) is { } field)
                            (field.Description, field.Mask, field.Required, field.DefaultValue) = (f!["description"]!.ToString(), f["mask"]!.ToString(), f["required"]!.GetValue<bool>(), f["defaultValue"]!.ToString());
                    await db.SaveChangesAsync(ct);
                    notes.Add("Neue Felder, Auswahleinträge und Ziele bleiben, damit kein gespeicherter Wert verloren geht. Du kannst sie von Hand löschen.");
                    break;
                }
                case ShareKinds.Language: await languages.UploadAsync(db, Read<LanguageFile>(raw)!, By, ct); break;
                case ShareKinds.View:
                {
                    if (local.Split('|', 4) is not [var owner, var area, var scope, var name] || Id(owner) != userAccess.UserId) throw new ShareException("Diese Filtervorlage gehört einem anderen Benutzer.");
                    var user = await db.Users.FirstAsync(u => u.Id == Id(owner), ct);
                    if (area == Columns) user.DeviceColumnsJson = raw["columns"]!.ToJsonString();
                    else SetViews(user, area, DeviceViews.Serialize([.. DeviceViews.Parse(ViewsOf(user, area)).Select(v => v.Name == name && v.Scope == scope ? v with { State = JsonSerializer.SerializeToElement(raw["state"]) } : v)]));
                    await db.SaveChangesAsync(ct);
                    break;
                }
                case ShareKinds.Message:
                {
                    var t = await db.Templates.FirstOrDefaultAsync(x => x.Id == id && x.Kind == MessageTexts.Kind, ct) ?? throw Gone();
                    (t.Json, t.UpdatedUtc, t.UpdatedBy) = (raw.ToJsonString(), now, By);
                    await db.SaveChangesAsync(ct);
                    break;
                }
                case ShareKinds.Network:
                {
                    var before = raw["kinds"]!.AsArray().Select(k => new NetworkDeviceKinds.Kind(k!["key"]!.ToString(), k["label"]!.ToString(), k["symbol"]!.ToString(), k["color"]!.ToString(), k["active"]!.GetValue<bool>())).ToDictionary(k => k.Key);
                    var used = (await db.NetworkDevices.AsNoTracking().Select(d => d.Kind).Distinct().ToListAsync(ct)).ToHashSet();
                    foreach (var k in NetworkDeviceKinds.All.Where(k => k.Own && !before.ContainsKey(k.Key))) if ((await DeviceCategories.RulesAsync(db, k.Key, ct)).Count > 0) used.Add(k.Key);
                    if (NetworkDeviceKinds.All.Any(k => !before.ContainsKey(k.Key) && used.Contains(k.Key))) notes.Add("Neue Kategorien, die schon ein Gerät oder eine Zuweisung benutzt, bleiben.");
                    Say(await categories.ChangeAsync(db, list => { list.RemoveAll(k => k.Own && !before.ContainsKey(k.Key) && !used.Contains(k.Key)); for (var i = 0; i < list.Count; i++) list[i] = before.GetValueOrDefault(list[i].Key, list[i]); return null; }, ct));
                    await ScanPorts.SaveAsync(db, [.. raw["ports"]!.AsArray().Select(p => p!.GetValue<int>())], ct);
                    break;
                }
                default: throw Gone();
            }
        }
        catch (ArgumentException e) { throw new ShareException(e.Message); }

        static void Say(string? problem) { if (problem is not null) throw new ShareException(problem); }
    }

    /// <summary>Überträgt einen gesicherten Stand auf die Zeile in der Datenbank. Was darin fehlt, bleibt.</summary>
    private static void Fill<T>(T row, JsonObject raw) where T : class
    {
        foreach (var p in typeof(T).GetProperties().Where(p => p is { CanWrite: true, CanRead: true }))
            if (raw.TryGetPropertyValue(JsonNamingPolicy.CamelCase.ConvertName(p.Name), out var value) && p.Name is not ("Id" or "Name")) p.SetValue(row, value.Deserialize(p.PropertyType, ShareEntry.Json));
            else if (p.PropertyType.IsValueType && Nullable.GetUnderlyingType(p.PropertyType) is not null && !raw.ContainsKey(JsonNamingPolicy.CamelCase.ConvertName(p.Name)) && p.Name is "OnceAt" or "PausedUntilUtc") p.SetValue(row, null);
    }
}
