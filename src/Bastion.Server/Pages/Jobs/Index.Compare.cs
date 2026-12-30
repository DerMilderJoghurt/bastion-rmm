using System.Globalization;
using System.Text;
using System.Text.Json;
using Bastion.Server.Baselines;
using Bastion.Server.Data;
using Bastion.Server.Jobs;
using Bastion.Server.Languages;
using Bastion.Server.Library;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Jobs;

/// <summary>Ergebnisse vergleichen (ab 0.113.0): der letzte Lauf je Gerät nebeneinander, mit allem, was das Skript zurückgab.</summary>
public sealed partial class IndexModel
{
    private const int MaxColumns = 30, MaxCell = 300, MaxCompared = 2000;

    /// <summary>Spalten sind Rückgaben. Fehlt eine auf einem Gerät, steht dort null.</summary>
    private sealed record Compared(JobDevice Device, JobRunEntity Run, IReadOnlyDictionary<string, string> Values, string Text);

    private async Task<(JobEntity Job, List<(string Key, string Label)> Columns, List<Compared> Rows)?> CompareAsync(Guid id, CancellationToken ct)
    {
        var v = await ViewerAsync(ct);
        if (!v.Book.Jobs.TryGetValue(id, out var job) || !v.Sees(job)) return null;
        var visible = v.Book.Devices.Values.Where(v.Sees).ToDictionary(d => d.Id);
        var last = await db.JobRuns.AsNoTracking().Where(r => r.JobId == id && r.FinishedUtc != null && r.StartedUtc != null).GroupBy(r => r.AgentId).Select(g => g.OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(r => r.Id).First()).ToListAsync(ct);
        var runs = (await db.JobRuns.AsNoTracking().Where(r => last.Contains(r.Id)).ToListAsync(ct)).Where(r => visible.ContainsKey(r.AgentId)).Take(MaxCompared).ToList();
        var labels = JobKinds.IsScript(job.Kind) ? scripts.Find(JobRules.Options(job).Runs)?.Definition?.Outputs.ToDictionary(o => o.Name, o => o.Label, StringComparer.OrdinalIgnoreCase) : null;
        List<(string Key, string Label)> columns = [];
        List<Compared> rows = [];
        foreach (var run in runs)
        {
            var (text, root) = JobKinds.IsScript(job.Kind) ? ScriptResults.Split(run.Output) : (run.Output.Trim(), null);
            Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
            void Put(string key, string label, string value)
            {
                if (key.Length == 0 || value.Length == 0) return;
                if (!columns.Exists(c => c.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
                {
                    if (columns.Count >= MaxColumns) return;
                    columns.Add((key, label));
                }
                values[key] = value.Length > MaxCell ? value[..MaxCell] + "…" : value;
            }
            if (ScriptResults.DataOf(root) is { ValueKind: JsonValueKind.Object } data)
            {
                if (job.Kind == JobKinds.Block) foreach (var r in BaselineService.Rows(data)) Put(r.Name, r.Name, r.Text.Length > 0 ? r.Text : r.State);
                else
                    foreach (var p in data.EnumerateObject())
                        // Status und Zusammenfassung stehen schon in den festen Spalten.
                        if (p.Value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.Null) && p.Name is not ("status" or "summary"))
                            Put(p.Name, labels?.GetValueOrDefault(p.Name) is { Length: > 0 } label ? label : p.Name, p.Value.ToString());
            }
            rows.Add(new(visible[run.AgentId], run, values, text.Length > MaxCell ? text[..MaxCell] + "…" : text));
        }
        rows.Sort((a, b) => string.Compare($"{a.Device.CustomerName}\n{a.Device.SiteName}\n{a.Device.Name}", $"{b.Device.CustomerName}\n{b.Device.SiteName}\n{b.Device.Name}", StringComparison.CurrentCultureIgnoreCase));
        return (job, columns, rows);
    }

    /// <summary>Der letzte fertige Lauf je Gerät nebeneinander, mit den Rückgaben als Spalten.</summary>
    public async Task<IActionResult> OnGetCompareAsync(Guid id, CancellationToken ct)
    {
        if (await CompareAsync(id, ct) is not { } c) return Answer(false, NoJob);
        return new JsonResult(new
        {
            ok = true, columns = c.Columns.Select(x => new { key = new Raw(x.Key), label = new Raw(x.Label) }),
            rows = c.Rows.Select(r => new
            {
                run = r.Run.Id, device = r.Device.Id, name = new Raw(r.Device.Name), customer = new Raw(r.Device.CustomerName), site = new Raw(r.Device.SiteName), zone = new Raw(r.Device.Zone.Id), r.Run.State, stateText = StateText(r.Run.State), at = Ms(r.Run.FinishedUtc), r.Run.Code, r.Run.Message,
                text = new Raw(r.Text), values = c.Columns.Select(x => r.Values.GetValueOrDefault(x.Key) is { } value ? new Raw(value) : null),
            }),
        });
    }

    /// <summary>Der Vergleich als Tabelle zum Speichern.</summary>
    public async Task<IActionResult> OnGetCompareFileAsync(Guid id, CancellationToken ct)
    {
        if (await CompareAsync(id, ct) is not { } c) return NotFound();
        var text = new StringBuilder();
        void Row(IEnumerable<string?> cells) => text.AppendJoin(';', cells.Select(Csv.Cell)).Append("\r\n");
        Row([.. new[] { "Kunde", "Standort", "Gerät", "Status", "Abgeschlossen", "Rückgabewert", "Meldung" }.Select(h => Texts.Say(h)), .. c.Columns.Select(x => x.Label), Texts.Say("Ausgabe")]);
        foreach (var r in c.Rows)
            Row([r.Device.CustomerName, r.Device.SiteName, r.Device.Name, Texts.Say(StateText(r.Run.State)), r.Run.FinishedUtc is { } at ? TimeZoneInfo.ConvertTime(at, r.Device.Zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "", r.Run.Code?.ToString(CultureInfo.InvariantCulture), Texts.Say(r.Run.Message),
                .. c.Columns.Select(x => r.Values.GetValueOrDefault(x.Key)), r.Text]);
        var name = string.Concat(c.Job.Name.Select(x => char.IsLetterOrDigit(x) || x is '-' or '_' ? x : '-'));
        return File(Csv.Bytes(text), "text/csv", $"job-{name}-{time.GetUtcNow().ToLocalTime():yyyy-MM-dd}.csv");
    }
}
