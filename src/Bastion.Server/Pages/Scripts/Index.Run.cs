using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Library;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Scripts;

// Skripte am Gerät: „Skript ausführen“ und der Test im Editor.
public sealed partial class IndexModel
{
    private async Task<IQueryable<AgentEntity>> DevicesAsync(string permission, CancellationToken ct)
        => UserAccess.FilterDevices(db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null), await userAccess.GetAsync(ct), permission);

    private const string NoDevice = "Dieses Gerät gibt es nicht, oder dir fehlt das Recht, dort Skripte auszuführen.";

    private async Task<(AgentEntity? Agent, string? Problem)> DeviceAsync(Guid id, CancellationToken ct)
    {
        if (await (await DevicesAsync(Permissions.LibraryRun, ct)).FirstOrDefaultAsync(a => a.Id == id, ct) is not { } agent) return (null, NoDevice);
        // Wer an einem Gerät das Terminal sperrt, will dort auch keine Skripte.
        return await gate.DenyAsync(agent, ct, RemoteFunctions.Shell) is { } locked ? (null, locked) : (agent, null);
    }

    /// <summary>Was das Fenster braucht, um nach den Werten zu fragen. Kennwörter kommen nie mit.</summary>
    internal static object Asking(ScriptDefinition d) => new { inputs = d.Shown().Inputs, mask = d.Mask };

    /// <summary>Freigegebene Skripte für das Formular eines Jobs oder Checks und die eigenen Felder, aus denen Werte kommen können.</summary>
    /// <param name="use">job, check oder workflow.</param>
    public async Task<IActionResult> OnGetPickAsync(string? use, CancellationToken ct)
    {
        return new JsonResult(new
        {
            ok = true, allowed = (await userAccess.GetAsync(ct)).HasAny(Permissions.LibraryRun),
            scripts = index.All.Where(s => (use == "workflow" ? ScriptIndex.UnusableInWorkflow(s) : ScriptIndex.Unusable(s, use == "check")) is null).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(s => new { s.Id, s.Name, description = Say(s.Description), s.Category, s.Definition!.Language, platforms = s.Definition.Platforms, s.Definition.Seconds, s.Definition.User, asking = Asking(s.Definition) }),
            fields = (await db.CustomFields.AsNoTracking().OrderBy(f => f.Name).Select(f => new { f.TechName, f.Name }).ToListAsync(ct)).Select(f => new { key = f.TechName, f.Name }),
        });
    }

    /// <summary>Alle Geräte, auf denen der Benutzer Skripte ausführen darf, für den Test im Editor.</summary>
    public async Task<IActionResult> OnGetDevicesAsync(CancellationToken ct)
    {
        var rows = await (await DevicesAsync(Permissions.LibraryRun, ct)).OrderBy(a => a.Hostname).Select(a => new { a.Id, a.Hostname, a.OsPlatform, Customer = a.Site == null ? "" : a.Site.Customer!.Name }).ToListAsync(ct);
        return new JsonResult(new { ok = true, devices = rows.Select(a => new { a.Id, a.Hostname, platform = a.OsPlatform, a.Customer, online = tracker.IsConnected(a.Id) }) });
    }

    /// <summary>Freigegebene Skripte mit Einsatz „Job“, die auf dieses Gerät passen.</summary>
    public async Task<IActionResult> OnGetDeviceAsync(Guid agent, CancellationToken ct)
    {
        var (device, problem) = await DeviceAsync(agent, ct);
        if (device is null) return Answer(false, problem!);
        var list = index.All.Where(s => ScriptIndex.Unusable(s, check: false) is null && ScriptRules.Runs(s.Definition!, device.OsPlatform)).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return new JsonResult(new
        {
            ok = true, device.Hostname, platform = device.OsPlatform, online = tracker.IsConnected(device.Id),
            scripts = list.Select(s => new { s.Id, s.Name, description = Say(s.Description), s.Category, s.Definition!.Language, s.Definition.Seconds, s.Definition.User, asking = Asking(s.Definition), problem = ScriptLauncher.Unable(s.Definition, s.Name, device) }),
        });
    }

    /// <param name="values">Je Eingabe der Wert als JSON: {"Name":"Wert"}. Was fehlt, kommt aus dem eigenen Feld oder der Vorgabe.</param>
    private static Dictionary<string, ScriptValue>? Values(string? values)
    {
        if (string.IsNullOrWhiteSpace(values)) return [];
        try
        {
            using var doc = JsonDocument.Parse(values);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            return doc.RootElement.EnumerateObject().Where(p => p.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Object or JsonValueKind.Array))
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => new ScriptValue(ScriptValue.Fixed, g.Last().Value.ValueKind == JsonValueKind.String ? g.Last().Value.GetString()! : g.Last().Value.GetRawText()), StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException) { return null; }
    }
    private const string BadValues = "Die Werte lassen sich nicht lesen.";

    /// <param name="wait">So viele Sekunden auf die Ausgabe warten, höchstens 45.</param>
    public async Task<IActionResult> OnPostRunAsync(Guid agent, Guid script, string? values, int? wait, CancellationToken ct)
    {
        var (device, problem) = await DeviceAsync(agent, ct);
        if (device is null) return Answer(false, problem!);
        var found = index.Find(script);
        if (ScriptIndex.Unusable(found, check: false) is { } unusable) return Answer(false, unusable);
        if (Values(values) is not { } given) return Answer(false, BadValues);
        // Ein leer gelassenes Feld heißt: eigenes Feld oder Vorgabe.
        foreach (var name in given.Where(g => g.Value.Value.Length == 0 || g.Value.Value == ScriptMask.Stars).Select(g => g.Key).ToList()) given.Remove(name);
        var (clean, wrong) = index.Clean(found!, given);
        return wrong is not null ? Answer(false, wrong) : await StartAsync(ScriptUse.Of(found)!, device, clean, ScriptRunEntity.ByHand, wait, ct);
    }

    /// <param name="Script">Vorhandenes Skript. Ohne <paramref name="Definition"/> läuft seine neueste Fassung.</param>
    public sealed record TestInput(Guid Agent, Guid? Script, string? Name, ScriptDefinition? Definition, JsonElement? Values);

    /// <summary>Lässt eine Fassung einmal auf einem Gerät laufen, auch eine ungeprüfte. Das kommt einer Freigabe für dieses Gerät gleich und braucht deshalb dasselbe Recht.</summary>
    public async Task<IActionResult> OnPostTestAsync([FromBody] TestInput input, CancellationToken ct)
    {
        if (!await library.MayReleaseAsync(ct)) return Denied(Permissions.LibraryRelease);
        var (device, problem) = await DeviceAsync(input.Agent, ct);
        if (device is null) return Answer(false, problem!);
        var script = input.Script is { } id ? await db.Scripts.AsNoTracking().Include(s => s.Current).FirstOrDefaultAsync(s => s.Id == id, ct) : null;
        if (input.Script is not null && script is null) return Answer(false, ScriptLibrary.Missing);
        var known = script?.Current is { } current ? ScriptDefinition.Parse(current.DefinitionJson) : null;
        // Was im Editor steht, kann noch Kennwörter im Klartext oder als *** enthalten. Beides wird hier genauso behandelt wie beim Speichern.
        var (definition, wrong) = input.Definition is { } d ? library.Prepare(script?.Id ?? Guid.Empty, d, script?.Current) : (known, null);
        if (definition is null) return Answer(false, wrong ?? ScriptLibrary.Missing);
        var name = script?.Name ?? (string.IsNullOrWhiteSpace(input.Name) ? "Neues Skript" : input.Name.Trim() is var n && n.Length > ScriptRules.MaxName ? n[..ScriptRules.MaxName] : input.Name.Trim());
        if (Values(input.Values?.GetRawText()) is not { } given) return Answer(false, BadValues);
        foreach (var empty in given.Where(g => g.Value.Value.Length == 0 || g.Value.Value == ScriptMask.Stars).Select(g => g.Key).ToList()) given.Remove(empty);
        var vault = script?.Id ?? Guid.Empty;
        var (clean, bad) = index.Clean(new(vault, name, "", "", true, true, "", "", 0, definition), given);
        return bad is not null ? Answer(false, bad) : await StartAsync(new(script?.Id, vault, name, input.Definition is null ? script?.Current?.Number ?? 0 : 0, definition), device, clean, ScriptRunEntity.ByTest, 0, ct);
    }

    private const int MaxWait = 45;

    private async Task<IActionResult> StartAsync(ScriptUse use, AgentEntity device, Dictionary<string, ScriptValue> values, string occasion, int? wait, CancellationToken ct)
    {
        var (run, problem) = await launcher.StartAsync(use, device, values, occasion, ct);
        if (run is null) return Answer(false, problem!);
        return await launcher.WaitAsync(run.Id, Math.Clamp(wait ?? MaxWait, 0, MaxWait), ct) is { } now ? new JsonResult(await ShowAsync(now, device.Hostname, 0, ct)) : Answer(false, NoRun);
    }

    // ---------- Läufe ----------
    private const string NoRun = "Diesen Lauf gibt es nicht mehr.";
    /// <summary>Mehr Ausgabe auf einmal bringt ein KI-Programm nicht unter.</summary>
    private const int Part = 40_000;

    private Task<object> ShowAsync(ScriptRunEntity r, string hostname, int from, CancellationToken ct) => ScriptRunView.ShowAsync(db, r, hostname, time.GetUtcNow(), from, library.ByKey ? Part : null, ct, launcher.Seen(r));

    public async Task<IActionResult> OnGetOutputAsync(Guid id, int? wait, int from, CancellationToken ct)
    {
        var devices = (await DevicesAsync(Permissions.LibraryView, ct)).Select(a => a.Id);
        if (!await db.ScriptRuns.AnyAsync(r => r.Id == id && devices.Contains(r.AgentId), ct) || await launcher.WaitAsync(id, Math.Clamp(wait ?? 0, 0, MaxWait), ct) is not { } run) return Answer(false, NoRun);
        return new JsonResult(await ShowAsync(run, await db.Agents.Where(a => a.Id == run.AgentId).Select(a => a.Hostname).FirstOrDefaultAsync(ct) ?? "", from, ct));
    }

    /// <summary>Läufe ohne Job, die neuesten zuerst.</summary>
    public async Task<IActionResult> OnGetRunsAsync(Guid? agent, Guid? script, int? take, CancellationToken ct)
    {
        var devices = await DevicesAsync(Permissions.LibraryView, ct);
        var now = time.GetUtcNow();
        var rows = await db.ScriptRuns.AsNoTracking().Where(r => (agent == null || r.AgentId == agent) && (script == null || r.ScriptId == script) && r.Occasion != ScriptRunEntity.ByCheck).Join(devices, r => r.AgentId, a => a.Id, (r, a) => new
        {
            r.Id, r.Name, r.ScriptId, r.Number, r.AgentId, a.Hostname, r.Occasion, r.Actor, r.StartedUtc, r.FinishedUtc, r.State, r.Message, r.ExitCode, r.Problem, r.Milliseconds, r.Seconds,
        }).OrderByDescending(r => r.StartedUtc).Take(Math.Clamp(take ?? 100, 1, 500)).ToListAsync(ct);
        return new JsonResult(new
        {
            ok = true,
            runs = rows.Select(r => new
            {
                r.Id, r.Name, script = r.ScriptId, r.Number, device = r.AgentId, r.Hostname, r.Occasion, by = r.Actor, started = Ms(r.StartedUtc), finished = Ms(r.FinishedUtc),
                state = ScriptLauncher.Lost(new() { StartedUtc = r.StartedUtc, FinishedUtc = r.FinishedUtc, Seconds = r.Seconds }, now) ? "lost" : r.State, summary = Say(r.Message), r.ExitCode, r.Problem, milliseconds = r.Milliseconds,
            }),
        });
    }
}
