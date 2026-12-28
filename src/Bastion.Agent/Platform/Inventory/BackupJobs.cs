using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Agent.Actions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform.Inventory;

/// <param name="Result">ok, warn, bad oder null, solange er läuft.</param>
internal sealed record BackupRun(DateTimeOffset Start, DateTimeOffset? End, string? Result, string? Mode = null, long? Size = null, int? Percent = null, string? Note = null, BackupMore? More = null)
{
    public bool Running => Result is null;
}

/// <summary>Was ein Programm sonst noch über einen Lauf weiß (ab 0.80.0). Alles kann fehlen.</summary>
/// <param name="Speed">Byte je Sekunde.</param>
/// <param name="Objects">Je Zeile eine Maschine: Name, Ergebnis, verarbeitet, gelesen, übertragen, Sekunden und Meldung, durch Tabulator getrennt.</param>
/// <param name="Log">Je Zeile ein Eintrag.</param>
internal sealed record BackupMore(long? Processed = null, long? Read = null, long? Sent = null, long? Speed = null, string? Neck = null, string? Target = null, string? Version = null, string? Objects = null, string? Log = null);

/// <param name="Id">Kennung im Programm, null = unbekannt.</param>
/// <param name="Type">Womit das Programm ihn startet.</param>
/// <param name="Modes">Mögliche Arten zu starten, durch Leerzeichen getrennt, leer = lässt sich nicht starten.</param>
/// <param name="Stops">Mögliche Arten abzubrechen, siehe <see cref="BackupAreas.StopSoft"/>.</param>
/// <param name="Locked">Warum sich der Auftrag nicht starten lässt.</param>
/// <param name="Outcome">Letztes Ergebnis bei Programmen, die keine Läufe mit Uhrzeit nennen.</param>
/// <param name="Busy">Läuft gerade, ohne dass der Beginn bekannt ist.</param>
/// <param name="Fault">Woran die Abfrage gescheitert ist, siehe <see cref="BackupAreas.FaultDenied"/>.</param>
internal sealed record BackupJob(string Product, string? Id, string Name, string? Kind, string Type, string Modes, IReadOnlyList<BackupRun> Runs, DateTimeOffset? Next = null, string? Target = null, string? Note = null, bool Enabled = true, string? Problem = null,
    string? Stops = null, string? Locked = null, string? Failed = null, string? Fault = null, string? Version = null, string? About = null, string? Outcome = null, bool Busy = false);

/// <summary>Angaben zu einem Lauf in die Form von Bastion bringen.</summary>
internal static partial class BackupText
{
    /// <summary>Der Engpass, wie ihn Veeam nennt.</summary>
    internal static string? Neck(string? name) => name?.Trim().ToLowerInvariant() switch { null or "" or "none" or "notdefined" or "unknown" => null, "source" => "Quelle", "proxy" => "Proxy", "network" => "Netzwerk", "target" => "Ziel", "sourcewan" or "source wan accelerator" => "WAN-Beschleuniger der Quelle", "targetwan" or "target wan accelerator" => "WAN-Beschleuniger am Ziel", _ => name!.Trim() };

    /// <summary>So viele Zeilen, wie der Server speichert. Fehler und Warnungen haben Vorrang vor dem Rest, die Reihenfolge bleibt.</summary>
    internal static string? Fit(IReadOnlyList<string> lines, int max = 3900)
    {
        if (lines.Count == 0) return null;
        var (keep, left) = (new bool[lines.Count], max);
        foreach (var urgent in new[] { true, false })
            for (var i = 0; i < lines.Count; i++)
                if (!keep[i] && Urgent().IsMatch(lines[i]) == urgent && lines[i].Length + 1 <= left) { keep[i] = true; left -= lines[i].Length + 1; }
        return string.Join('\n', lines.Where((_, i) => keep[i])) is { Length: > 0 } text ? text : lines[0][..Math.Min(lines[0].Length, max)];
    }

    [GeneratedRegex(@"\t(?:bad|warn)\t|\b(?:Failed|Error|Warning|Fehler|Warnung)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)] private static partial Regex Urgent();
}

/// <summary>
/// Sicherungen mit Veeam Backup &amp; Replication, Veeam Agent und der Windows-Sicherung (ab 0.79.0), dazu Cove, NAKIVO und Acronis (ab 0.102.0). Alles liest das Konto SYSTEM mit seinen eigenen Rechten.
/// Nur NAKIVO verlangt eine Anmeldung, sie bleibt auf dem Gerät. Inhalte der Sicherungen liest Bastion nie.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class BackupJobs
{
    private static readonly Lock Gate = new();
    /// <summary>Aufträge und Verlauf entstehen zusammen. Der zweite Bereich nimmt, was der erste eben gelesen hat.</summary>
    private static readonly Dictionary<string, (DateTime At, List<AreaRow> Rows)> Ready = [];

    public static List<AreaRow>? Collect(string kind)
    {
        lock (Gate)
        {
            if (Ready.Remove(kind, out var known) && DateTime.UtcNow - known.At < TimeSpan.FromMinutes(2)) return known.Rows;
            if (All() is not { } jobs) return null;
            var (list, runs) = (JobRows(jobs), RunRows(jobs));
            if (jobs.Any(j => j.Busy || j.Runs.Any(r => r.Running))) SystemInventory.Again?.Invoke(BackupAreas.Jobs);
            var other = kind == BackupAreas.Jobs ? BackupAreas.Runs : BackupAreas.Jobs;
            Ready[other] = (DateTime.UtcNow, kind == BackupAreas.Jobs ? runs : list);
            return kind == BackupAreas.Jobs ? list : runs;
        }
    }

    /// <returns>null = keines der Programme ist da.</returns>
    public static List<BackupJob>? All()
    {
        var (jobs, found) = (new List<BackupJob>(), false);
        foreach (var source in new Func<List<BackupJob>?>[] { VeeamServer.Jobs, VeeamAgent.Jobs, WindowsBackup.Jobs, CoveBackup.Jobs, NakivoBackup.Jobs, AcronisBackup.Jobs })
            if (source() is { } list) { found = true; jobs.AddRange(list); }
        return found ? jobs : null;
    }

    internal static List<AreaRow> JobRows(IEnumerable<BackupJob> jobs) => jobs.Select(j =>
    {
        var (now, last) = (j.Runs.FirstOrDefault(r => r.Running), j.Runs.FirstOrDefault(r => !r.Running));
        var (state, tone) = j.Problem is not null ? ("Nicht lesbar", "bad") : now is not null ? (now.Percent is { } p ? $"Läuft, {p} %" : "Läuft", "info") : j.Busy ? ("Läuft", "info") : last is null && j.Outcome is not null ? Result(j.Outcome) : last is null ? ("Noch kein Lauf", "warn") : Result(last.Result);
        return new AreaRow(("title", j.Name), ("product", j.Product), ("kind", j.Kind), ("state", state), ("tone", tone), ("last", last?.End ?? last?.Start), ("mode", last?.Mode), ("duration", last is null ? null : Duration(last)), ("size", last?.Size), ("next", j.Next), ("target", j.Target),
            ("plan", j.Enabled ? null : "Zeitplan ausgeschaltet"), ("note", j.Problem ?? (now is null ? last?.Note : null) ?? j.Note),
            ("result", last?.Result ?? j.Outcome), ("id", j.Id), ("type", j.Type), ("modes", j.Modes), ("running", now is null && !j.Busy ? 0 : 1), ("percent", now?.Percent), ("begun", now?.Start),
            ("version", j.Version), ("about", j.About), ("stops", j.Stops), ("locked", j.Locked), ("failed", j.Failed), ("fault", j.Problem is null ? null : j.Fault ?? BackupAreas.FaultOther));
    }).ToList();

    internal static List<AreaRow> RunRows(IEnumerable<BackupJob> jobs) => jobs.SelectMany(j => j.Runs.Where(r => !r.Running).Take(BackupAreas.RunsPerJob).Select(r =>
    {
        var (state, tone) = Result(r.Result);
        return (r.Start, Row: new AreaRow(("start", r.Start), ("title", j.Name), ("product", j.Product), ("state", state), ("tone", tone), ("mode", r.Mode), ("duration", Duration(r)), ("size", r.Size), ("note", r.Note), ("id", j.Id), ("end", r.End),
            ("processed", r.More?.Processed), ("read", r.More?.Read), ("sent", r.More?.Sent), ("speed", r.More?.Speed), ("neck", r.More?.Neck), ("target", r.More?.Target ?? j.Target), ("version", r.More?.Version), (BackupAreas.Objects, r.More?.Objects), (BackupAreas.Log, r.More?.Log)));
    })).OrderByDescending(r => r.Start).Select(r => r.Row).ToList();

    private static (string, string) Result(string? result) => result switch { "ok" => ("Erfolgreich", "ok"), "warn" => ("Mit Warnung", "warn"), "bad" => ("Fehlgeschlagen", "bad"), _ => ("Unbekannt", "info") };

    internal static string? Duration(BackupRun run)
    {
        if (run.End is not { } end || end <= run.Start) return null;
        var t = end - run.Start;
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours} Std. {t.Minutes} Min." : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} Min." : $"{(int)t.TotalSeconds} Sek.";
    }

    /// <summary>Antwort der Skripte für Veeam Backup &amp; Replication und die Windows-Sicherung.</summary>
    internal static List<BackupJob> Parse(string json, string product)
    {
        if (json.Length == 0) return [];
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray().Select(e => new BackupJob(product, Text(e, "id"), Text(e, "name") ?? "Ohne Namen", Text(e, "kind"), Text(e, "type") ?? "", Text(e, "modes") ?? "",
            !e.TryGetProperty("runs", out var runs) || runs.ValueKind != JsonValueKind.Array ? [] : runs.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object && Time(r, "start") is not null).Select(r =>
            {
                var result = Text(r, "result");
                return new BackupRun(Time(r, "start")!.Value, Time(r, "end"), result switch { "running" => null, "ok" or "warn" or "bad" => result, _ => "unknown" }, Text(r, "mode"), Number(r, "size") is > 0 and var s ? s : null, Number(r, "percent") is >= 0 and <= 100 and var p ? (int)p : null, Text(r, "note"), More(r));
            }).OrderByDescending(r => r.Start).ToList(),
            Time(e, "next"), Text(e, "target"), Text(e, "note"), Text(e, "enabled") != "0", Stops: Text(e, "stops"), Version: Text(e, "version"), About: Text(e, "about"))).ToList();

        static BackupMore? More(JsonElement r)
        {
            static long? Positive(JsonElement e, string name) => Number(e, name) is > 0 and var n ? n : null;
            var objects = At(r, "objects") is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray().Where(o => o.ValueKind == JsonValueKind.Object).Select(o => string.Join('\t', new[] { Text(o, "name"), Text(o, "result"), Positive(o, "processed")?.ToString(), Positive(o, "read")?.ToString(), Positive(o, "sent")?.ToString(), Positive(o, "seconds")?.ToString(), Text(o, "note") }.Select(t => t is null ? "" : Regex.Replace(t, @"\s+", " ")))).ToList() : [];
            var log = At(r, "log") is { ValueKind: JsonValueKind.Array } lines ? lines.EnumerateArray().Where(l => l.ValueKind == JsonValueKind.String).Select(l => CleanText.Of(l.GetString())!.Trim()).Where(l => l.Length > 0).ToList() : [];
            var more = new BackupMore(Positive(r, "processed"), Positive(r, "read"), Positive(r, "sent"), Positive(r, "speed"), BackupText.Neck(Text(r, "neck")), Text(r, "target"), Text(r, "version"), BackupText.Fit(objects), BackupText.Fit(log));
            return more == new BackupMore() ? null : more;
        }
        static JsonElement? At(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? v : null;
        static string? Text(JsonElement e, string name) => At(e, name) is { } v && CleanText.Of(v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText())?.Trim() is { Length: > 0 } text ? text : null;
        static long? Number(JsonElement e, string name) => At(e, name) is { ValueKind: JsonValueKind.Number } v && v.TryGetDouble(out var d) && double.IsFinite(d) && Math.Abs(d) < 9e15 ? (long)d : null;
        static DateTimeOffset? Time(JsonElement e, string name) => Number(e, name) is > 315_532_800_000 and < 253_402_300_000_000 and var ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
    }

    internal static BackupProgressList Progress()
    {
        var (jobs, loading, errors) = (new List<BackupProgress>(), false, new List<string>());
        if (VeeamAgent.Installed) jobs.AddRange(VeeamAgent.Running());
        foreach (var running in new Func<List<BackupProgress>>[] { CoveBackup.Running, NakivoBackup.Running, AcronisBackup.Running })
            try { jobs.AddRange(running()); } catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) { errors.Add(ex.Message); }
        foreach (var (there, watcher) in new[] { (VeeamServer.Installed, VeeamServer.Watcher), (WindowsBackup.HasServerBackup, WindowsBackup.Watcher) })
        {
            if (!there) continue;
            var (list, error) = watcher.Ask();
            if (error is not null) errors.Add(error); else if (list is null) loading = true; else jobs.AddRange(list);
        }
        return new(jobs, loading, errors.Count == 0 ? null : string.Join(" ", errors));
    }
}

/// <summary>
/// Ein PowerShell-Prozess, der den Fortschritt laufend ausgibt. Das Modul von Veeam braucht Sekunden zum Laden, für jede Abfrage wäre das zu viel.
/// Fragt eine Minute niemand mehr, läuft er aus.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class BackupWatcher(string product, Func<(string Script, string? Program)> source)
{
    private readonly Lock _gate = new();
    private Task? _task;
    private List<BackupProgress>? _latest;
    private string? _error;
    private DateTime _asked, _failed;

    public (List<BackupProgress>? Jobs, string? Error) Ask()
    {
        lock (_gate)
        {
            _asked = DateTime.UtcNow;
            // Lässt Veeam den Agent nicht hinein, hilft sofortiges Wiederholen nicht.
            if (_task is null or { IsCompleted: true } && (_error is null || DateTime.UtcNow - _failed > TimeSpan.FromMinutes(2))) { _error = null; _task = Task.Run(RunAsync); }
            return (_latest, _error);
        }
    }

    private async Task RunAsync()
    {
        try
        {
            while (true)
            {
                var (script, program) = source();
                var result = await PowerShellRunner.RunAsync(script, timeout: TimeSpan.FromMinutes(5), program: program, onLine: line => { if (Read(line, product) is { } jobs) lock (_gate) _latest = jobs; });
                if (result.ExitCode != 0) throw new InvalidOperationException(result.Error.Length > 0 ? result.Error : "PowerShell hat die Abfrage abgebrochen.");
                lock (_gate) if (DateTime.UtcNow - _asked > TimeSpan.FromMinutes(1)) { _latest = null; return; }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { lock (_gate) (_latest, _failed, _error) = (null, DateTime.UtcNow, $"{product}: {ex.Message}"); }
    }

    internal static List<BackupProgress>? Read(string line, string product)
    {
        if (!line.StartsWith('[')) return null;
        try { using var doc = JsonDocument.Parse(line); return doc.RootElement.EnumerateArray().Select(e => new BackupProgress(product, e.GetProperty("id").GetString(), CleanText.Of(e.GetProperty("name").GetString()) ?? "", e.GetProperty("percent") is { ValueKind: JsonValueKind.Number } p && p.TryGetDouble(out var d) && d is >= 0 and <= 100 ? (int)d : null)).ToList(); }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }
}
