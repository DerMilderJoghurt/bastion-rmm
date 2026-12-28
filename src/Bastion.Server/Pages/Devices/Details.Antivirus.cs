using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.Defender;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>Reiter „Virenscanner“ (ab 0.100.0): alle erkannten Virenscanner, Funde, Einstellungen und Ausnahmen. Aufträge laufen über OnPostSystemAct, Werte und Ausnahmen über die Seite „Windows Defender“.</summary>
public sealed partial class DetailsModel
{
    /// <summary>Netzwerkgeräte mit kleinem Agent haben keinen Virenscanner.</summary>
    public bool CanAntivirus => CanSystem && (May(Permissions.ServicesViewAntivirus) || May(Permissions.ServicesViewDefender)) && Device.SmallJson is null && Device.OsPlatform is "windows" or "linux" or "macos";

    /// <summary>set (einstellen), weaken (abschwächen) und exclude (Ausnahmen), was davon erlaubt ist.</summary>
    public string AntivirusRights { get; private set; } = "";

    /// <param name="refresh">Erst live abfragen.</param>
    public async Task<IActionResult> OnGetAntivirusAsync(Guid id, bool refresh, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ServicesViewAntivirus, track: false, ct);
        // Den Reiter gibt es auch für alle, die nur Windows Defender betreuen.
        if (denied is ForbidResult) (agent, _) = await AuthorizeAsync(id, Permissions.ServicesViewDefender, track: false, ct);
        if (agent is null) return denied!;
        string? problem = null;
        if (refresh)
        {
            // Die Ausnahmen führt ein eigener Bereich, samt denen aus einer Richtlinie.
            foreach (var kind in agent.OsPlatform == "windows" ? new[] { DefenderExclusions.Area, AvArea.Area } : [AvArea.Area])
            {
                var live = await actions.RunAsync(agent.Id, AgentActions.SystemList, new Dictionary<string, string> { ["kind"] = kind }, CurrentUser, ct);
                if (!live.Ok) { problem = live.Message; continue; }
                string? part;
                try { part = JsonNode.Parse(live.Output ?? "{}")?[kind]?.ToJsonString(); } catch (System.Text.Json.JsonException) { part = null; }
                if (await StoreAsync(agent, kind, part, ct) is null && kind == AvArea.Area) problem = "Antwort des Geräts unlesbar.";
            }
        }
        var kinds = new[] { AvArea.Area, DefenderExclusions.Area };
        var saved = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agent.Id && kinds.Contains(s.Kind)).ToDictionaryAsync(s => s.Kind, ct);
        var state = DefenderCheck.Read(saved.GetValueOrDefault(AvArea.Area)?.DataJson);
        var (online, old) = (tracker.IsConnected(agent.Id), !AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.AntivirusMinVersion));
        var windows = agent.OsPlatform == "windows";
        var plan = windows ? (await defenderRules.ResolveAsync(db, db.Agents.Where(a => a.Id == agent.Id), ct))[agent.Id] : DefenderPlan.Nothing;
        var above = windows ? await defenderRules.AboveAsync(db, DefenderOrigin.Device, agent.Id, ct) : DefenderPlan.Nothing;
        var last = windows ? await db.DefenderStates.AsNoTracking().FirstOrDefaultAsync(s => s.AgentId == agent.Id, ct) : null;
        var verdict = DefenderCheck.Judge(plan, state, last, agent.AgentVersion);
        static object? Shown(PlannedValue? v) => v is null ? null : new { v.Value, v.From.Level, from = v.From.Text };

        var listed = AreaRows.Read(saved.GetValueOrDefault(DefenderExclusions.Area)?.DataJson).Select(r => (Kind: r.GetValueOrDefault("kind") as string ?? "", Value: r.GetValueOrDefault("title") as string ?? "", Origin: r.GetValueOrDefault("origin") as string)).ToList();
        string? KindOf(string label) => new[] { DefenderExclusions.Path, DefenderExclusions.Extension, DefenderExclusions.Process }.FirstOrDefault(k => DefenderExclusions.Label(k) == label);
        var planned = plan.Exclusions.ToDictionary(x => x.Entry.Key, StringComparer.OrdinalIgnoreCase);
        var there = listed.Select(r => $"{KindOf(r.Kind)}|{r.Value}").ToHashSet(StringComparer.OrdinalIgnoreCase);
        object Row(string? kind, string label, string value, string? origin, PlannedExclusion? from, bool waits)
        {
            var (rate, tone) = kind is null ? ("", null) : DefenderExclusions.Rate(kind, value);
            return new { kind, kindText = label, value, rate, tone, note = from?.Entry.Note, level = from?.From.Level, target = from?.From.Id, origin = from is not null ? from.From.Level == DefenderOrigin.Device ? "Dieses Gerät" : from.From.Text : origin, own = from is null ? origin == "Dieses Gerät" : from.From.Level == DefenderOrigin.Device, waits };
        }
        return new JsonResult(new
        {
            ok = problem is null, message = problem, online, at = saved.GetValueOrDefault(AvArea.Area)?.AtUtc, windows, old = old ? AgentFeatures.AntivirusMinVersion : null, version = agent.AgentVersion, state,
            verdict = new { verdict.State, verdict.Done, verdict.Total, verdict.Reason, gaps = verdict.Gaps.Select(g => new { g.Key, g.Why }) },
            offlineNever = OfflineRisk.Never(agent),
            // Hinweis zu BitLocker vor der Prüfung beim Neustart, null = Windows fragt nicht nach einem Schlüssel.
            offline = windows && await OfflineRisk.ForAsync(db, HttpContext.RequestServices.GetRequiredService<BitLockerKeys>(), agent.Id, ct) is { } risk ? new { risk.Kind, risk.Text, suspend = risk.CanSuspend && (await userAccess.GetAsync(ct)).Has(Permissions.BitLockerManageSuspend, agent.Site?.CustomerId) } : null,
            plan = plan.Values.ToDictionary(v => v.Key, v => Shown(v.Value)), above = above.Values.ToDictionary(v => v.Key, v => Shown(v.Value)),
            exclusions = listed.Select(r => Row(KindOf(r.Kind), r.Kind, r.Value, r.Origin, planned.GetValueOrDefault($"{KindOf(r.Kind)}|{r.Value}"), false))
                .Concat(plan.Exclusions.Where(x => !there.Contains(x.Entry.Key)).Select(x => Row(x.Entry.Kind, DefenderExclusions.Label(x.Entry.Kind)!, x.Entry.Value, null, x, true))),
        });
    }
}
