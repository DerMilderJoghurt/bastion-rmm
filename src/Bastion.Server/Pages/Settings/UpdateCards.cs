using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>
/// Automatik, Reihenfolge und Paketquelle auf „Agent-Version“, „Sensoren“ (ab 0.78.0) und „Zusatzprogramme“ (ab 0.80.0). Alle Seiten zeigen dieselben Karten, gespeichert wird getrennt.
/// </summary>
/// <param name="Type">Worum es geht: <see cref="Agents"/>, <see cref="Sensors"/> oder <see cref="Tools"/>. So heißen auch die Zuweisungen, die nur hierfür gedacht sind.</param>
/// <param name="May">Darf der Benutzer etwas ändern?</param>
/// <param name="Waiting">Was das Einschalten der Automatik sofort verteilt, etwa „Agent 0.83.0“.</param>
/// <param name="Rules">Zuweisungen, die zur Auswahl stehen.</param>
public sealed record UpdateCards(string Type, bool May, AgentRolloutSettings Order, bool Ordered, string? Waiting, IReadOnlyList<UpdateCards.StageRow> Stages, int OtherDevices, IReadOnlyList<AssignmentTarget> Rules,
    bool Enabled, int IntervalHours, AgentSourceSettings Source, string? LastError, DateTimeOffset? LastCheckUtc, bool Internet = false)
{
    public sealed record StageRow(AgentStage Stage, string Name, string Href, bool Active, int Devices);
    public const string Agents = "agent", Sensors = "sensors", Tools = "tools";

    /// <summary>Texte, in denen sich die Seiten unterscheiden.</summary>
    /// <param name="Goes">„Neue … gehen dann ohne deine Freigabe an die Geräte“.</param>
    /// <param name="Held">Was trotz Automatik auf eine Freigabe wartet.</param>
    public sealed record Words(string Page, string Auto, string Goes, string Held, string Order, string Pick, string Search, string? OrderHint = null);
    public Words Text => Type switch
    {
        Sensors => new("/Settings/Sensors", "Sensor-Updates automatisch installieren", "Neue Sensoren und Versionen von GitHub gehen dann ohne deine Freigabe an die Geräte",
            "Hochgeladene Dateien, zurückgezogene Versionen und solche, die auf einem Gerät gescheitert sind, warten weiter auf dich.", "Reihenfolge der Sensor-Updates",
            "Auswählbar sind Zuweisungen vom Typ „Sensor-Updates“ oder „Alle“.", "Regelmäßig nach neuen Sensoren suchen", "Mitgelieferte Sensoren und solche, die ein Gerät noch gar nicht hat, warten nicht."),
        Tools => new("/Settings/AgentTools", "PowerShell 7 und ffmpeg automatisch aktualisieren", "Neue Versionen gehen dann ohne deine Freigabe an die Windows-Geräte",
            "Zurückgezogene Versionen und solche, die auf einem Gerät gescheitert sind, warten weiter auf dich.", "Reihenfolge für PowerShell 7 und ffmpeg",
            "Auswählbar sind Zuweisungen vom Typ „Zusatzprogramme“ oder „Alle“.", "Regelmäßig nach neuen Versionen suchen", "Die Version aus dem Image wartet nie, damit kein Gerät ohne die Programme bleibt."),
        _ => new("/Settings/AgentVersion", "Agent-Updates automatisch installieren", "Neue Versionen von GitHub und aus dem Image gehen dann ohne deine Freigabe an die Geräte",
            "Hochgeladene Pakete, zurückgezogene Versionen und solche, die auf einem Gerät gescheitert sind, warten weiter auf dich.", "Reihenfolge der Agent-Updates",
            "Auswählbar sind Zuweisungen vom Typ „Agent-Updates“ oder „Alle“.", "Regelmäßig nach neuen Agents suchen"),
    };
    public string IntervalLabel => AgentSourceSettings.Label(IntervalHours);

    /// <param name="hits">Je Gerät die Zuweisung, die es trifft.</param>
    public static async Task<(IReadOnlyList<StageRow> Stages, int Others, IReadOnlyList<AssignmentTarget> Rules)> StagesAsync(BastionDbContext db, AgentRolloutSettings order, string type, IReadOnlyList<Guid?> hits, CancellationToken ct)
    {
        var rules = await AssignmentTargets.LoadAsync(db, ct);
        var used = (order.Stages ?? []).Select(s => s.RuleId).ToHashSet();
        return ([.. (order.Stages ?? []).Select(s => (Stage: s, Rule: rules.FirstOrDefault(r => r.Id == s.RuleId))).Where(x => x.Rule is not null)
                .Select(x => new StageRow(x.Stage, x.Rule!.Name, x.Rule.Href, x.Rule.Active, hits.Count(h => h == x.Stage.RuleId)))],
            hits.Count(h => h is null), [.. rules.Where(r => r.Type == type || r.Type == "all" || used.Contains(r.Id))]);
    }

    /// <summary>Liest den Dialog „Reihenfolge“. Die Listen gehören zeilenweise zusammen, die Zeile ohne Zuweisung gilt für alle übrigen Geräte.</summary>
    public static async Task<(AgentRolloutSettings? Order, string Text, string? Problem)> ReadStagesAsync(BastionDbContext db, AgentRolloutSettings before, string[]? rule, int[]? days, string[]? from, string[]? to, bool hold, CancellationToken ct)
    {
        const string Bad = "Nicht gespeichert: ";
        if (rule is null || days is null || from is null || to is null || rule.Length != days.Length || rule.Length != from.Length || rule.Length != to.Length) return (null, "", Bad + "Die Eingabe war unvollständig.");
        var known = (await AssignmentTargets.LoadAsync(db, ct)).ToDictionary(r => r.Id, r => r.Name);
        List<AgentStage> stages = [];
        AgentStage? others = null;
        for (var i = 0; i < rule.Length; i++)
        {
            if (ParseStage(rule[i], days[i], from[i], to[i], out var problem) is not { } stage) return (null, "", Bad + problem);
            if (stage.RuleId is not { } id) { others = stage; continue; }
            if (!known.ContainsKey(id)) return (null, "", Bad + "Eine der Zuweisungen gibt es nicht mehr.");
            if (stages.Any(s => s.RuleId == id)) return (null, "", Bad + $"„{known[id]}“ kommt doppelt vor.");
            stages.Add(stage);
        }
        if (others == new AgentStage()) others = null;
        return (before with { Stages = stages.Count == 0 ? null : stages, Others = others, HoldOnFailure = hold },
            string.Join("; ", stages.Select(s => $"{known[s.RuleId!.Value]}: {s.Label}").Append($"Alle übrigen: {(others ?? new()).Label}")) + (hold ? "" : "; bei Fehlern nicht anhalten"), null);
    }

    internal static AgentStage? ParseStage(string? rule, int days, string? from, string? to, out string? problem)
    {
        problem = null;
        Guid? id = null;
        if (!string.IsNullOrEmpty(rule))
        {
            if (!Guid.TryParse(rule, out var parsed)) { problem = "Bitte in jeder Zeile eine Zuweisung wählen."; return null; }
            id = parsed;
        }
        if (days is < AgentStage.Manual or > AgentStage.MaxDays) { problem = $"Bitte eine Wartezeit bis {AgentStage.MaxDays} Tage wählen."; return null; }
        if (days == AgentStage.Manual || string.IsNullOrEmpty(from) && string.IsNullOrEmpty(to)) return new AgentStage(id, days);
        if (!AgentStage.TryTime(from, out _) || !AgentStage.TryTime(to, out _) || from == to) { problem = "Bitte zwei verschiedene Uhrzeiten angeben oder beide leer lassen."; return null; }
        return new AgentStage(id, days, from, to);
    }

    /// <summary>Liest den Dialog „Paketquelle“. Repository und Schlüssel gelten für Agents und Sensoren.</summary>
    public static (AgentSourceSettings? Source, string? Problem) ReadSource(AgentSourceSettings before, string? repository, string? publicKey, int interval)
    {
        const string Bad = "Nicht gespeichert: ";
        if (AgentSource.NormalizeRepository(repository) is not { } repo) return (null, Bad + "Bitte das GitHub-Repository als „name/repository“ angeben.");
        var key = publicKey?.Trim() ?? "";
        if (key.Length > 0 && AgentSourceSettings.TryKey(key) is null) return (null, Bad + "Der Schlüssel ist kein öffentlicher Ed25519-Schlüssel (44 Zeichen, Base64).");
        if (!AgentSourceSettings.IsInterval(interval)) return (null, Bad + "Bitte einen Abstand zwischen 1 Stunde und 30 Tagen wählen.");
        // Die Sperre für gelöschte Versionen gilt nur für die Quelle, aus der sie kamen.
        return (before with { Repository = repo, PublicKey = key, Skip = repo == before.Repository ? before.Skip : null }, null);
    }

    public static string SourceText(bool enabled, int hours, AgentSourceSettings before, AgentSourceSettings now)
        => $"{(enabled ? "ein" : "aus")}, {now.Repository}, {AgentSourceSettings.Label(hours)}{(now.PublicKey == before.PublicKey ? "" : ", Schlüssel geändert: " + (now.PublicKey.Length == 0 ? "keiner" : now.PublicKey))}";

    /// <summary>Warum ein Gerät noch wartet.</summary>
    public static string Explain(AgentWait wait)
    {
        var text = wait.Reason switch
        {
            AgentWaitReason.Manual => "Nur von Hand",
            AgentWaitReason.Failed => "Die Version ist auf einem anderen Gerät gescheitert",
            AgentWaitReason.Time when wait.From is { } from => $"Ab {from.ToLocalTime():dd.MM.yyyy HH:mm}",
            _ => "Wird gleich zugeordnet",
        };
        return wait.Rule is null ? text : $"{text} ({wait.Rule})";
    }
}
