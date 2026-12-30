using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Commands;
using Bastion.Server.CustomFields;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Library;

/// <summary>Skript in genau der Fassung, die laufen soll.</summary>
/// <param name="Script">null = eigenes zur Selbstheilung.</param>
/// <param name="Vault">Skript, zu dem verschlüsselte Vorgaben gehören.</param>
public sealed record ScriptUse(Guid? Script, Guid Vault, string Name, int Number, ScriptDefinition Definition)
{
    public Blocks.DeviceBlock? Block { get; init; }
    /// <summary>Was nur der Server weiß, siehe <see cref="Blocks.BlockCatalog.System"/>.</summary>
    public IReadOnlyDictionary<string, string>? System { get; init; }
    public static ScriptUse? Of(IndexedScript? s) => s?.Definition is { } d ? new(s.Block is null ? s.Id : null, s.Id, s.Name, s.Number, d) { Block = s.Block } : null;
}

/// <summary>Auftrag fürs Gerät samt allem, was danach zum Auswerten nötig ist.</summary>
/// <param name="Shown">Werte zum Anzeigen, Kennwörter als ***.</param>
public sealed record PreparedScript(ScriptUse Use, Dictionary<string, string> Args, Dictionary<string, string> Shown, IReadOnlyList<string> Secrets);

/// <summary>Wer ein Skript gestartet hat, wenn der Start erst nach seiner Anfrage kommt.</summary>
/// <param name="Own">Selbst eingegeben statt aus der Bibliothek.</param>
public sealed record ScriptStarter(Guid? User, string Name, string Ip, bool Own);

/// <summary>Kennwörter und Fassung der Läufe, die gerade unterwegs sind. Nur im Arbeitsspeicher.</summary>
public sealed class ScriptFlights
{
    public sealed record Flight(ScriptUse Use, IReadOnlyList<string> Secrets, DateTimeOffset Until, Func<IServiceProvider, ScriptRunEntity, ScriptOutcome, Task>? Done = null);
    private readonly ConcurrentDictionary<Guid, Flight> _open = new();
    public void Add(Guid run, Flight flight, DateTimeOffset now)
    {
        foreach (var (id, f) in _open) if (f.Until < now) _open.TryRemove(id, out _);
        _open[run] = flight;
    }
    /// <summary>Variablen aus dem Test im Editor. Sie können Vertrauliches enthalten und stehen deshalb nie in der Datenbank.</summary>
    private readonly ConcurrentDictionary<Guid, (IReadOnlyList<ScriptVariableDto> List, DateTimeOffset Until)> _seen = new();
    public void Keep(Guid run, IReadOnlyList<ScriptVariableDto>? variables, DateTimeOffset now)
    {
        foreach (var (id, s) in _seen) if (s.Until < now) _seen.TryRemove(id, out _);
        if (variables is not null) _seen[run] = (variables, now.AddMinutes(15));
    }
    public IReadOnlyList<ScriptVariableDto>? Seen(Guid run, DateTimeOffset now) => _seen.TryGetValue(run, out var s) && s.Until > now ? s.List : null;

    public bool Has(Guid run) => _open.ContainsKey(run);
    public Flight? Take(Guid run) => _open.TryRemove(run, out var flight) ? flight : null;
}

/// <summary>
/// Startet Skripte aus der Bibliothek auf Geräten und wertet aus, was sie melden. Für Jobs, Checks, Selbstheilung, den Test im Editor und „Skript ausführen“ am Gerät derselbe Weg.
/// </summary>
public sealed class ScriptLauncher(BastionDbContext db, ScriptIndex index, ScriptVault vault, ScriptFlights flights, IDataProtectionProvider protection, AgentActionService actions, AgentConnectionTracker tracker, AuditLog audit,
    CommandSignals signals, CustomFieldService fields, Blocks.BlockService blocks, IServiceProvider services, TimeProvider time, ILogger<ScriptLauncher> logger)
{
    public const int MaxOpen = 20;

    /// <summary>Kann das Skript auf diesem Gerät laufen? null = ja, sonst der Grund.</summary>
    public static string? Unable(ScriptDefinition d, string name, AgentEntity agent)
    {
        if (agent.OsPlatform is not ("windows" or "linux" or "macos") || !SmallAgents.Can(agent, AgentActions.ScriptRun)) return "Auf diesem Gerät kann der Agent keine Skripte ausführen.";
        if (!ScriptRules.Runs(d, agent.OsPlatform)) return $"„{name}“ ist nicht für das Betriebssystem dieses Geräts gedacht.";
        var min = MinAgent(d.For(agent.OsPlatform));
        return AgentFeatures.Supports(agent.AgentVersion, min) ? null : $"Dieses Skript braucht Agent {min} oder neuer, installiert ist {agent.AgentVersion}.";
    }

    /// <summary>Einfache Skripte laufen auch auf älteren Agents.</summary>
    public static string MinAgent(ScriptDefinition d)
        => ScriptSetupDto.Plain(d.Shell, d.Script, new(d.Edition, d.Bits, d.User, d.Inputs.Count > 0 ? [new("X", "text", "")] : null)) ? AgentFeatures.ScriptsMinVersion : AgentFeatures.LibraryScriptsMinVersion;

    /// <summary>Holt die Werte zusammen und baut den Auftrag. Es zählt: hier eingetragen, sonst das eigene Feld der Eingabe, sonst ihre Vorgabe.</summary>
    public async Task<(PreparedScript? Prepared, string? Problem)> PrepareAsync(ScriptUse use, AgentEntity agent, IReadOnlyDictionary<string, ScriptValue>? given, CancellationToken ct, bool test = false)
    {
        var d = use.Definition;
        if (Unable(d, use.Name, agent) is { } unable) return (null, unable);
        d = d.For(agent.OsPlatform);
        use = use with { Definition = d };
        ScriptValue? Given(ScriptInput i) => given?.FirstOrDefault(g => g.Key.Equals(i.Name, StringComparison.OrdinalIgnoreCase)).Value;
        var names = d.Inputs.Select(i => Given(i) is { Mode: ScriptValue.Field } f ? f.Value : i.Field).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var known = await DeviceFields.LoadAsync(db, protection, names, agent.Id, ct);
        List<ScriptValueDto> values = [];
        Dictionary<string, string> shown = [];
        foreach (var i in d.Inputs)
        {
            string? value = null;
            var secret = i.Type == ScriptTypes.Password;
            if (Given(i) is { } g && g.Mode is ScriptValue.Fixed or ScriptValue.Field)
            {
                if (g.Mode == ScriptValue.Fixed) value = secret ? vault.Open(use.Vault, i.Name, g.Value) ?? "" : g.Value;
                else if (known.GetValueOrDefault(g.Value) is { Value: { Length: > 0 } v } f) { value = v; secret |= f.Secret; }
            }
            else if (i.Field.Length > 0 && known.GetValueOrDefault(i.Field) is { Value: { Length: > 0 } v } f) { value = v; secret |= f.Secret; }
            if (string.IsNullOrEmpty(value)) value = i.Type == ScriptTypes.Password ? vault.Open(use.Vault, i.Name, i.Default) : i.Default;
            if (use.Block is not null && !secret && value?.Contains('{') == true) value = await blocks.PlaceAsync(agent, value, ct);
            var (clean, problem) = ScriptTypes.Clean(i.Type, i.Label, value, i.Options);
            if (problem is not null) return (null, problem);
            if (clean.Length == 0)
            {
                if (i.Required && use.System?.GetValueOrDefault("modus") != Blocks.BlockModes.Revert && shown.GetValueOrDefault(Blocks.BlockModes.Input) != Blocks.BlockModes.Revert) return (null, $"Für „{i.Label}“ gibt es auf diesem Gerät keinen Wert.");
                // Ohne Wert gilt, was das Skript selbst als Vorgabe hat.
                continue;
            }
            // Auch ein Wert aus einem Kennwortfeld bleibt verdeckt, wenn die Eingabe selbst nur Text ist.
            values.Add(new(i.Name, secret && i.Type == ScriptTypes.Text ? ScriptTypes.Password : i.Type, clean));
            shown[i.Name] = secret ? ScriptMask.Stars : clean;
        }
        if (use.Block is { } block)
            foreach (var (name, value) in await blocks.SystemAsync(block, agent, shown.GetValueOrDefault(Blocks.BlockModes.Input), use.System, shown, ct))
                values.Add(new(name, d.System.First(s => s.Name == name).Type, value));
        // Fertige Aktionen geben ihre Werte immer selbst aus.
        var reads = use.Block is null && AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.ScriptVariablesMinVersion);
        List<string> back = reads ? [.. d.Outputs.Select(o => o.Name).Where(ScriptNames.Valid)] : [];
        var setup = new ScriptSetupDto(d.Edition, d.Bits, d.User, values.Count == 0 ? null : values, back.Count == 0 ? null : back, reads && test);
        var args = new Dictionary<string, string> { ["shell"] = d.Shell, ["script"] = d.Script, ["limit"] = d.Seconds.ToString(CultureInfo.InvariantCulture) };
        if (!ScriptSetupDto.Plain(d.Shell, d.Script, setup)) args[ScriptSetupDto.Key] = JsonSerializer.Serialize(setup, JsonSerializerOptions.Web);
        return (new(use, args, shown, ScriptMask.Secrets(setup)), null);
    }

    /// <summary>Startet ein Skript für sich allein, also ohne Job.</summary>
    /// <param name="actor">Wer im Protokoll steht, wenn niemand angemeldet ist, zum Beispiel ein Check.</param>
    /// <param name="done">Läuft nach dem Speichern des Ergebnisses.</param>
    /// <param name="batch">Siehe <see cref="ScriptBatches"/>.</param>
    public async Task<(ScriptRunEntity? Run, string? Problem)> StartAsync(ScriptUse use, AgentEntity agent, IReadOnlyDictionary<string, ScriptValue>? values, string occasion, CancellationToken ct, string? actor = null, Guid? check = null,
        Func<IServiceProvider, ScriptRunEntity, ScriptOutcome, Task>? done = null, Guid? batch = null, ScriptStarter? by = null)
    {
        var (prepared, problem) = await PrepareAsync(use, agent, values, ct, occasion == ScriptRunEntity.ByTest);
        if (prepared is null) return (null, problem);
        if (!tracker.IsConnected(agent.Id)) return (null, AgentActionService.Offline);
        var now = time.GetUtcNow();
        if (await db.ScriptRuns.CountAsync(r => r.AgentId == agent.Id && r.FinishedUtc == null && r.StartedUtc > now.AddHours(-2), ct) >= MaxOpen) return (null, "Auf diesem Gerät laufen schon zu viele Skripte. Warte, bis sie fertig sind.");
        actor ??= audit.Actor;
        var run = new ScriptRunEntity
        {
            Id = Guid.NewGuid(), ScriptId = use.Script, Number = use.Number, AgentId = agent.Id, Name = use.Name, Occasion = occasion, Actor = actor.Length > 64 ? actor[..64] : actor, CheckId = check, Seconds = use.Definition.Seconds,
            Block = use.Block?.Key, BatchId = batch, StartedUtc = now, ValuesJson = JsonSerializer.Serialize(prepared.Shown),
        };
        db.ScriptRuns.Add(run);
        // Vor dem Auftrag ans Gerät: Ein kurzes Skript ist fertig, bevor die Antwort hier ankommt.
        await db.SaveChangesAsync(CancellationToken.None);
        if (batch is not null) await db.ScriptBatchDevices.Where(d => d.BatchId == batch && d.AgentId == agent.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.RunId, run.Id), CancellationToken.None);
        var detail = use.Number > 0 ? $"{use.Name}, Fassung {use.Number}" : use.Name;
        if (by is not null) await audit.WriteAsAsync(by.User, by.Name, by.Own ? "script.own" : "script.run", agent, by.Own ? $"{use.Name}, {use.Definition.Language}" : detail, CancellationToken.None, jobId: run.Id.ToString(), ip: by.Ip);
        else if (occasion == ScriptRunEntity.ByHeal) await audit.WriteAsAsync(null, actor, "script.heal", agent, detail, CancellationToken.None, jobId: run.Id.ToString());
        else if (occasion is not (ScriptRunEntity.ByCheck or ScriptRunEntity.ByCondition or ScriptRunEntity.ByBaseline)) await audit.WriteAsync(occasion == ScriptRunEntity.ByTest ? "script.test" : "script.run", agent, detail, CancellationToken.None, jobId: run.Id.ToString());
        flights.Add(run.Id, new(use, prepared.Secrets, now.AddSeconds(run.Seconds).AddMinutes(30), done), now);
        prepared.Args["id"] = run.Id.ToString();
        var answer = await actions.RunAsync(agent.Id, AgentActions.ScriptRun, prepared.Args, actor, CancellationToken.None);
        if (answer.Ok) return (run, null);
        db.Entry(run).State = EntityState.Detached;
        await FinishAsync(agent.Id, new(run.Id, null, "", "", answer.Message, 0), CancellationToken.None);
        return (null, answer.Message);
    }

    /// <summary>Der Agent meldet, was herauskam.</summary>
    /// <returns>false = der Lauf gehört nicht hierher.</returns>
    public async Task<bool> FinishAsync(Guid agent, ScriptResultDto result, CancellationToken ct)
    {
        if (await db.ScriptRuns.FirstOrDefaultAsync(r => r.Id == result.Id && r.AgentId == agent, ct) is not { } run) return false;
        if (run.FinishedUtc is not null) return true;
        var flight = flights.Take(run.Id);
        // Nach einem Neustart des Servers ist nur noch die Fassung bekannt, Kennwörter hat dann der Agent schon verdeckt.
        var definition = flight?.Use.Definition ?? Blocks.BlockCatalog.Find(run.Block)?.Script.Definition ?? await OwnAsync(db, run, ct) ?? ScriptDefinition.Parse(await db.ScriptVersions.AsNoTracking().Where(v => v.ScriptId == run.ScriptId && v.Number == run.Number).Select(v => v.DefinitionJson).FirstOrDefaultAsync(ct));
        result = Clean(result, flight?.Secrets ?? []);
        if (run.Occasion == ScriptRunEntity.ByTest) flights.Keep(run.Id, result.Variables, time.GetUtcNow());
        result = ScriptResults.WithVariables(definition, result);
        var outcome = ScriptResults.Read(definition, result);
        (run.FinishedUtc, run.ExitCode, run.Milliseconds, run.TimedOut, run.Truncated) = (time.GetUtcNow(), result.ExitCode, result.Milliseconds, result.TimedOut, result.Truncated);
        (run.Output, run.Errors, run.Problem, run.Program) = (result.Output, result.Errors, string.IsNullOrWhiteSpace(result.Problem) ? null : result.Problem, result.Program ?? "");
        (run.State, run.Message) = (outcome.State, outcome.Message);
        // So genau steht es auch im Verlauf des Checks.
        if (run.Occasion == ScriptRunEntity.ByCheck) run.ResultUtc = new(run.FinishedUtc.Value.UtcTicks - run.FinishedUtc.Value.UtcTicks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);
        if (run.Occasion != ScriptRunEntity.ByTest && run.Problem is null) run.Trouble = await FillAsync(definition, outcome.Data, agent, run.Name, ct);
        await db.SaveChangesAsync(CancellationToken.None);
        db.Entry(run).State = EntityState.Detached;
        if (run.Occasion is not (ScriptRunEntity.ByCheck or ScriptRunEntity.ByBaseline)) await audit.CompleteJobAsync(agent, run.Id.ToString(), run.State != ScriptOutcome.Bad, run.Problem ?? run.Message);
        signals.Finished(run.Id);
        if (flight?.Done is { } done)
            try { await done(services, run, outcome); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Ergebnis von „{Script}“ auf {AgentId} nicht weitergegeben", run.Name, agent); }
        return true;
    }

    /// <summary>Selbst eingegebenes Skript eines Laufs, null = es kam aus der Bibliothek.</summary>
    internal static async Task<ScriptDefinition?> OwnAsync(BastionDbContext db, ScriptRunEntity run, CancellationToken ct)
        => run.BatchId is { } batch && await db.ScriptBatches.AsNoTracking().Where(b => b.Id == batch).Select(b => b.DefinitionJson).FirstOrDefaultAsync(ct) is { } json ? ScriptDefinition.Parse(json) : null;

    /// <summary>Kürzt, entfernt Nullzeichen und verdeckt Kennwörter.</summary>
    public static ScriptResultDto Clean(ScriptResultDto r, IReadOnlyList<string> secrets)
    {
        string Text(string? text, int max) => ScriptMask.Apply(CleanText.Of(text ?? ""), secrets) is var t && t.Length > max ? t[..max] : t;
        return r with
        {
            Output = Text(r.Output, ScriptResultDto.MaxOutput), Errors = Text(r.Errors, ScriptResultDto.MaxErrors), Problem = r.Problem is null ? null : Text(r.Problem.Trim(), 1000), Program = r.Program is null ? null : Text(r.Program.Trim(), 400),
            Milliseconds = Math.Max(0, r.Milliseconds), Truncated = r.Truncated || r.Output?.Length > ScriptResultDto.MaxOutput || r.Errors?.Length > ScriptResultDto.MaxErrors,
            Variables = r.Variables?.Where(v => v is { Name.Length: > 0 and <= 200, Type.Length: < 20 }).Take(ScriptVariableDto.MaxCount).Select(v => new ScriptVariableDto(CleanText.Of(v.Name) ?? "", v.Type, v.Type == ScriptVariableDto.Secret ? "" : Text(v.Value, ScriptVariableDto.MaxValue),
                v.Items?.Take(ScriptVariableDto.MaxItems).Select(i => Text(i, ScriptVariableDto.MaxValue)).ToList())).ToList(),
        };
    }

    /// <summary>Trägt Rückgaben in eigene Felder des Geräts ein.</summary>
    /// <returns>Was nicht ging, null = alles in Ordnung.</returns>
    public async Task<string?> FillAsync(ScriptDefinition d, JsonElement? data, Guid agent, string by, CancellationToken ct)
    {
        List<string> trouble = [];
        var wanted = ScriptResults.Values(d, data);
        var names = wanted.Where(v => v.Output.Field.Length > 0).Select(v => v.Output.Field.ToLowerInvariant()).Distinct().ToList();
        if (names.Count > 0)
        {
            var known = await db.CustomFields.AsNoTracking().Where(f => names.Contains(f.TechName.ToLower())).ToDictionaryAsync(f => f.TechName.ToLowerInvariant(), ct);
            var kind = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agent, ct) is { } a ? CustomFieldRules.KindOf(a) : "";
            foreach (var (output, value, problem) in wanted.Where(v => v.Output.Field.Length > 0))
            {
                if (problem is not null) { trouble.Add(problem); continue; }
                if (!known.TryGetValue(output.Field.ToLowerInvariant(), out var field)) { trouble.Add($"Das eigene Feld „{output.Field}“ gibt es nicht mehr."); continue; }
                if (!FieldScripts.Allowed(field.Type)) { trouble.Add($"„{field.Name}“ lässt sich nicht von einem Skript füllen."); continue; }
                if (!CustomFieldRules.SettableAt(field, kind) || !(await FieldReach.LoadAsync(db, [field], "device", [agent], ct)).Covers(field, agent)) { trouble.Add($"„{field.Name}“ gibt es an diesem Gerät nicht."); continue; }
                if (string.IsNullOrEmpty(value)) continue;
                try { await fields.SetAsync(field, "device", agent, value, $"Skript „{by}“", ct, scripted: true); }
                catch (ArgumentException e) { trouble.Add(e.Message); }
                catch (DbUpdateException e) { logger.LogWarning(e, "Wert für {Field} von {AgentId} nicht gespeichert", field.TechName, agent); db.ChangeTracker.Clear(); trouble.Add($"„{field.Name}“ ließ sich nicht speichern."); }
            }
        }
        var text = string.Join(" ", trouble.Distinct());
        return text.Length == 0 ? null : text.Length > 1000 ? text[..1000] : text;
    }

    /// <summary>Wartet auf das Ergebnis, höchstens <paramref name="seconds"/>.</summary>
    public async Task<ScriptRunEntity?> WaitAsync(Guid id, int seconds, CancellationToken ct)
    {
        using var waiter = signals.Wait(id);
        var run = await db.ScriptRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (run is not { FinishedUtc: null } || seconds <= 0) return run;
        await Task.WhenAny(waiter.Done, Task.Delay(TimeSpan.FromSeconds(seconds), ct));
        ct.ThrowIfCancellationRequested();
        return await db.ScriptRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
    }

    /// <summary>Schon so lange still, dass keine Antwort mehr kommt.</summary>
    public static bool Lost(ScriptRunEntity r, DateTimeOffset now) => r.FinishedUtc is null && now > r.StartedUtc.AddSeconds(r.Seconds).AddMinutes(5);
    public const string LostText = "Das Gerät hat sich nicht mehr gemeldet. Vielleicht wurde es neu gestartet oder der Agent beendet.";

    /// <summary>Variablen aus einem Test, nur kurze Zeit und nur für den, der ihn gestartet hat.</summary>
    public IReadOnlyList<ScriptVariableDto>? Seen(ScriptRunEntity r) => r.Occasion == ScriptRunEntity.ByTest && r.Actor == (audit.Actor is { Length: > 64 } a ? a[..64] : audit.Actor) ? flights.Seen(r.Id, time.GetUtcNow()) : null;

    public ScriptIndex Index => index;
}
