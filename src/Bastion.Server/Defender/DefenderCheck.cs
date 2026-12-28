using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Defender;

/// <summary>Eine Vorgabe, die am Gerät nicht gilt.</summary>
/// <param name="Key">Schlüssel der Einstellung oder „Art|Wert“ einer Ausnahme.</param>
/// <param name="Why">policy, intune, tamper, paused, ignored, wait (noch nicht gesetzt) oder ein Text von Windows.</param>
public sealed record DefenderGap(string Key, string Why)
{
    public const string Wait = "wait", Paused = "paused";
    public string Title => DefenderSettings.Find(Key)?.Title ?? Key[(Key.IndexOf('|') + 1)..];
    public string Say(string? version = null) => Why switch
    {
        "policy" => $"{Title}: von einer Gruppenrichtlinie festgehalten", "intune" => $"{Title}: von Intune festgehalten", "tamper" => $"{Title}: vom Manipulationsschutz festgehalten",
        "missing" => $"{Title}: gibt es in dieser Windows-Version nicht", "ignored" => $"{Title}: von Defender nicht übernommen", Paused => $"{Title}: auf Zeit aus", Wait => $"{Title}: wird noch gesetzt", _ => $"{Title}: {Why}",
    };
}

/// <summary>Wie ein Gerät zu seinen Vorgaben steht.</summary>
/// <param name="State">none (nichts vorgegeben), ok, drift, wait, skipped (anderer Virenscanner), old (Agent zu alt).</param>
/// <param name="Reason">Bei skipped und old, warum.</param>
public sealed record DefenderVerdict(string State, int Done, int Total, IReadOnlyList<DefenderGap> Gaps, string? Reason = null)
{
    public const string None = "none", Ok = "ok", Drift = "drift", Wait = "wait", Skipped = "skipped", Old = "old";
}

/// <summary>Vergleicht den gemeldeten Stand eines Geräts mit seinen Vorgaben, für Anzeige und Durchsetzen gleich.</summary>
public static class DefenderCheck
{
    public static AntivirusStateDto? Read(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<AntivirusStateDto>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }
    public static IReadOnlyList<DefenderResultDto> Failed(DefenderStateEntity? row) => List<DefenderResultDto>(row?.FailedJson);
    public static IReadOnlyList<string> Placed(DefenderStateEntity? row) => List<string>(row?.PlacedJson);
    private static List<T> List<T>(string? json)
    {
        try { return json is null ? [] : JsonSerializer.Deserialize<List<T>>(json, JsonSerializerOptions.Web) ?? []; }
        catch (JsonException) { return []; }
    }

    /// <summary>Warum Bastion Defender hier nicht einstellt, null = tut es.</summary>
    public static string? Skipped(AntivirusStateDto state)
    {
        if (state.Defender is { Enabled: true }) return null;
        var other = state.Products.FirstOrDefault(p => p.Id != AvArea.Defender && p.State is "active" or "running")?.Name;
        return state.Defender is null ? "Defender ist auf diesem Gerät nicht installiert" : other is null ? "Defender ist aus" : $"Defender ist aus, solange {other} schützt";
    }

    /// <param name="again">Noch einmal versuchen, was beim letzten Mal scheiterte.</param>
    public static DefenderVerdict Judge(DefenderPlan plan, AntivirusStateDto? state, DefenderStateEntity? last, string? agentVersion, bool again = false)
    {
        var total = plan.Values.Count + plan.Exclusions.Count;
        if (total == 0) return new(DefenderVerdict.None, 0, 0, []);
        if (!AgentFeatures.Supports(agentVersion, AgentFeatures.AntivirusMinVersion)) return new(DefenderVerdict.Old, 0, total, [], $"Braucht Agent {AgentFeatures.AntivirusMinVersion} oder neuer");
        if (state is null) return new(DefenderVerdict.Wait, 0, total, []);
        if (Skipped(state) is { } why) return new(DefenderVerdict.Skipped, 0, total, [], why);
        var d = state.Defender!;
        var failed = again || last?.RuleKey != plan.Key ? [] : Failed(last).DistinctBy(f => f.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(f => f.Key, f => f.Why ?? "ignored", StringComparer.OrdinalIgnoreCase);
        List<DefenderGap> gaps = [];
        foreach (var (key, want) in plan.Values)
        {
            var s = DefenderSettings.Find(key)!;
            // Was es hier nicht gibt, ist keine Abweichung: Vorgaben gelten für Windows 10, 11 und Server zugleich.
            if (s.Server && !state.Server || !d.Values.TryGetValue(key, out var now)) { total--; continue; }
            if (DefenderSettings.Same(s, now, want.Value)) continue;
            var held = d.Locks?.GetValueOrDefault(key);
            if (held is "policy" or "intune" || held == "tamper" && DefenderSettings.Weaker(s, now, want.Value)) gaps.Add(new(key, held));
            else if (key == DefenderSettings.Realtime && d.PausedUntil is not null && want.Value == "1") gaps.Add(new(key, DefenderGap.Paused));
            else gaps.Add(new(key, failed.GetValueOrDefault(key) ?? DefenderGap.Wait));
        }
        var there = (d.Exclusions ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        gaps.AddRange(plan.Exclusions.Where(x => !there.Contains(x.Entry.Key)).Select(x => new DefenderGap(x.Entry.Key, d.CentralOnly is not null ? "policy" : failed.GetValueOrDefault(x.Entry.Key) ?? DefenderGap.Wait)));
        return new(gaps.Any(g => g.Why == DefenderGap.Wait) ? DefenderVerdict.Wait : gaps.Count > 0 ? DefenderVerdict.Drift : DefenderVerdict.Ok, total - gaps.Count, total, gaps);
    }
}

/// <summary>Was eine geänderte Vorgabe auf den Geräten schwächt.</summary>
/// <param name="Settings">Titel der Einstellungen, die danach schwächer sind.</param>
/// <param name="Weaker">Geräte, auf denen der Schutz wirklich nachlässt.</param>
/// <param name="Kept">Dort halten Manipulationsschutz oder Richtlinie den Wert fest.</param>
/// <param name="Skipped">Defender schützt dort nicht.</param>
/// <param name="Unknown">Dazu ist noch kein Stand gespeichert.</param>
public sealed record DefenderImpact(IReadOnlyList<string> Settings, IReadOnlyList<Guid> Weaker, int Kept, int Skipped, int Unknown)
{
    public bool Any => Settings.Count > 0;

    /// <param name="before">Was auf der Ebene bisher galt, eigene Werte und geerbte.</param>
    public static DefenderImpact Of(DefenderPlan before, DefenderPlan after, IEnumerable<(Guid Id, DefenderPlan Before, DefenderPlan After, AntivirusStateDto? State)> devices)
    {
        var titles = after.Values.Where(v => before.Values.GetValueOrDefault(v.Key)?.Value != v.Value.Value && DefenderSettings.Weaker(DefenderSettings.Find(v.Key)!, before.Values.GetValueOrDefault(v.Key)?.Value, v.Value.Value)).Select(v => v.Key).ToHashSet();
        List<Guid> weaker = [];
        var (kept, skipped, unknown) = (0, 0, 0);
        foreach (var (id, old, now, state) in devices)
        {
            var changed = now.Values.Where(v => old.Values.GetValueOrDefault(v.Key)?.Value != v.Value.Value).ToList();
            if (changed.Count == 0) continue;
            var down = changed.Where(v => DefenderSettings.Weaker(DefenderSettings.Find(v.Key)!, state?.Defender?.Values.GetValueOrDefault(v.Key) ?? old.Values.GetValueOrDefault(v.Key)?.Value, v.Value.Value)).Select(v => v.Key).ToList();
            if (down.Count == 0) continue;
            if (state is not null && DefenderCheck.Skipped(state) is not null) skipped++;
            else if (state is null) unknown++;
            else if (down.All(k => state.Defender!.Locks?.ContainsKey(k) == true)) kept++;
            else weaker.Add(id);
            titles.UnionWith(down);
        }
        return new([.. DefenderSettings.All.Where(s => titles.Contains(s.Key)).Select(s => s.Title)], weaker, kept, skipped, unknown);
    }
}
