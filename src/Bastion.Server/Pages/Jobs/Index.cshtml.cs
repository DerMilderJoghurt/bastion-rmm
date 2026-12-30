using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Jobs;
using Bastion.Server.Languages;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Jobs;

/// <summary>
/// Jobs (ab 0.100.0): Aufgaben, die von selbst auf Geräten laufen. Die Reiter zeichnet jobs.js, das auch den Reiter „Jobs“ am Gerät und unter „Alarme“ füllt.
/// Jeder sieht nur Jobs, die mindestens eins seiner Geräte treffen, und darin nur diese Geräte. Was ein Job tut, braucht zusätzlich das Recht dafür, sonst käme man über einen Job an Befehle.
/// </summary>
[RequirePermission(Permissions.JobsView)]
public sealed partial class IndexModel(BastionDbContext db, UserAccess userAccess, JobService service, JobSettings settings, RebootRules reboots, AgentConnectionTracker tracker, ScheduleZones zones, AuditLog audit, Library.ScriptIndex scripts, Updates.ExtensionCatalog extensions, TimeProvider time) : PageModel
{
    public const int MaxRuns = 5000, MaxDays = 365;
    public static readonly IReadOnlyList<(string Key, string Label, string Icon)> Tabs =
    [
        ("jobs", "Globale Jobs", "M13 2L4 14h7l-1 8 9-12h-7z"), ("single", "Einzelne Geräte", "M4 5h16v11H4zM9 20h6M12 16v4"), ("runs", "Ausführungen", "M12 21a9 9 0 1 0-8.500-6M3 20v-5h5M12 8v5l3 2"), ("restarts", "Neustarts", "M20 12a8 8 0 1 1-2.300-5.700M20 4v5h-5"),
    ];

    public string Tab { get; private set; } = "jobs";
    /// <summary>Wie viele Jobs in den beiden ersten Reitern stehen.</summary>
    public IReadOnlyDictionary<string, int> Count { get; private set; } = new Dictionary<string, int>();
    public bool CanManage { get; private set; }
    public bool CanRun { get; private set; }
    public bool CanSettings { get; private set; }

    public async Task OnGetAsync(string? tab, Guid? open, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        (CanManage, CanRun, CanSettings) = (access.HasAny(Permissions.JobsManageEdit), access.HasAny(Permissions.JobsRunStart), access.HasGlobal(Permissions.JobsManageEdit));
        if (Tabs.Any(t => t.Key == tab)) Tab = tab!;
        var v = new Viewer(access, service.Book);
        var jobs = v.Book.Jobs.Values.Where(v.Sees).ToList();
        Count = new Dictionary<string, int> { ["jobs"] = jobs.Count(j => !JobRules.ForOne(j)), ["single"] = jobs.Count(JobRules.ForOne) };
        // Ein Link auf einen Job öffnet den Reiter, in dem er steht.
        if (Tab is "jobs" or "single" && jobs.Find(j => j.Id == open) is { } wanted) Tab = JobRules.ForOne(wanted) ? "single" : "jobs";
    }

    private string By => User.FindFirst("bastion:display")?.Value is { Length: > 0 } name ? name : User.Identity?.Name ?? "";
    private static JsonResult Answer(bool ok, string message, Guid? id = null) => new(new { ok, message = Texts.Say(message), id });
    private static JsonResult Denied(string? message = null) => new(new { ok = false, message = Texts.Say(message ?? $"Dafür fehlt das Recht „{Permissions.LabelOf(Permissions.JobsManageEdit)}“.") }) { StatusCode = StatusCodes.Status403Forbidden };
    private const string NoJob = "Diesen Job gibt es nicht mehr.", NoRun = "Diesen Lauf gibt es nicht mehr.";

    /// <summary>Text eines Benutzers, den Bastion nicht übersetzt.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(RawText))]
    internal sealed record Raw(string Text);
    private sealed class RawText : System.Text.Json.Serialization.JsonConverter<Raw>
    {
        public override Raw Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) => new(reader.GetString() ?? "");
        public override void Write(System.Text.Json.Utf8JsonWriter writer, Raw value, System.Text.Json.JsonSerializerOptions options) => writer.WriteStringValue(value.Text);
    }

    private static long Ms(DateTimeOffset at) => at.ToUnixTimeMilliseconds();
    private static long? Ms(DateTimeOffset? at) => at?.ToUnixTimeMilliseconds();
    private static List<Guid> Ids(string? list) => [.. (list ?? "").Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => Guid.TryParse(x, out var id) ? id : default).Where(id => id != default).Distinct()];

    // ---------- Wer darf was ----------

    private sealed record Viewer(EffectiveAccess Access, JobBook Book)
    {
        public bool Sees(JobDevice d) => Access.Has(Permissions.JobsView, d.Customer);
        public bool Sees(Guid device) => Book.Devices.TryGetValue(device, out var d) && Sees(d);
        public bool Sees(JobEntity j) => Access.HasGlobal(Permissions.JobsView) || Book.Of(j.Id).Keys.Any(Sees) || j.Rules.Count == 0 && j.Devices.Any(Sees);
        /// <summary>Alle Geräte dieses Jobs, die der Benutzer sehen darf.</summary>
        public List<JobDevice> Of(JobEntity j) => [.. Book.Of(j.Id).Keys.Select(id => Book.Devices[id]).Where(Sees)];

        private bool Holds(JobEntity j, string permission) => j.Rules.Count > 0 || !j.Devices.Any(Book.Devices.ContainsKey) ? Access.HasGlobal(permission) : j.Devices.Where(Book.Devices.ContainsKey).All(id => Access.Has(permission, Book.Devices[id].Customer));
        /// <summary>Ein Job mit Zuweisungen gilt für alle Kunden, deshalb braucht er die Rechte für alle.</summary>
        /// <param name="right">Ohne Angabe: Darf er irgendetwas an dem Job ändern?</param>
        public bool Manages(JobEntity j, string right = Permissions.Any.JobsManage) => Holds(j, right) && JobKinds.RightOf(j) is { } kind && Holds(j, kind);
        public bool Runs(JobEntity j, JobDevice d) => Access.Has(Permissions.JobsRunStart, d.Customer) && JobKinds.RightOf(j) is { } kind && Access.Has(kind, d.Customer);
    }

    private async Task<Viewer> ViewerAsync(CancellationToken ct) => new(await userAccess.GetAsync(ct), service.Book);
    private static string Missing(JobEntity j, string right) => $"Dafür fehlt das Recht „{Permissions.LabelOf(JobKinds.RightOf(j) ?? right)}“ oder „{Permissions.LabelOf(right)}“" + (j.Rules.Count > 0 ? " für alle Kunden." : ".");

    // ---------- Läufe ----------

    /// <summary>Ein Lauf ohne seine Ausgaben, die können groß sein. <c>Output</c> und <c>Errors</c> sind nur der Anfang für die Spalte „Ausgabe“.</summary>
    private sealed record RunLine(Guid Id, Guid Job, Guid Device, string State, string Occasion, string By, DateTimeOffset Slot, DateTimeOffset Until, DateTimeOffset Created, DateTimeOffset? Started, DateTimeOffset? Finished, bool Late, string Message, int? Code, DateTimeOffset? Acked, string? AckedBy, string? AckNote, string Output, string Errors)
    {
        public bool Open => State is JobRunEntity.Waiting or JobRunEntity.Running;
        /// <summary>Ein Fehler, um den sich noch niemand gekümmert hat.</summary>
        public bool Failed => State == JobRunEntity.Failed && Acked is null;
    }
    private static readonly System.Linq.Expressions.Expression<Func<JobRunEntity, RunLine>> Line = r => new(r.Id, r.JobId, r.AgentId, r.State, r.Occasion, r.By, r.SlotUtc, r.UntilUtc, r.CreatedUtc, r.StartedUtc, r.FinishedUtc, r.Late, r.Message, r.Code, r.AckUtc, r.AckBy, r.AckNote, r.Output.Length > Peek ? r.Output.Substring(0, Peek) : r.Output, r.Errors.Length > Peek ? r.Errors.Substring(0, Peek) : r.Errors);
    private const int Peek = 300;
    private static string FirstLine(RunLine r) => (r.Output + "\n" + r.Errors).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(l => l is not ("{" or "[")) is { } line ? line.Length > 160 ? line[..160] + "…" : line : "";

    /// <summary>Der letzte Lauf je Job und Gerät.</summary>
    private async Task<Dictionary<(Guid Job, Guid Device), RunLine>> LastAsync(Guid? job, Guid? device, CancellationToken ct)
    {
        var runs = db.JobRuns.AsNoTracking().Where(r => (job == null || r.JobId == job) && (device == null || r.AgentId == device));
        var ids = await runs.GroupBy(r => new { r.JobId, r.AgentId }).Select(g => g.OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(r => r.Id).First()).ToListAsync(ct);
        return (await db.JobRuns.AsNoTracking().Where(r => ids.Contains(r.Id)).Select(Line).ToListAsync(ct)).ToDictionary(r => (r.Job, r.Device));
    }

    private static string StateText(string state) => state.Length == 0 ? "Noch nicht gelaufen" : JobRules.Label(JobRules.States, state);

    /// <summary>Was zu einem Lauf statt einer leeren Meldung dasteht.</summary>
    private string Words(RunLine r, DateTimeOffset now) => r.Message.Length > 0 ? r.Message : r.State switch
    {
        JobRunEntity.Waiting when r.Until > now && service.Held(r.Id) => $"Beginnt, sobald der andere Job auf diesem Gerät fertig ist, spätestens am {TimeZoneInfo.ConvertTime(r.Until, TimeZoneInfo.Local):dd.MM.yyyy 'um' HH:mm} Uhr",
        JobRunEntity.Waiting => r.Until > now ? $"Beginnt, sobald das Gerät bereit ist, spätestens am {TimeZoneInfo.ConvertTime(r.Until, TimeZoneInfo.Local):dd.MM.yyyy 'um' HH:mm} Uhr" : "Beginnt gleich",
        JobRunEntity.Running => "Läuft gerade", _ => "",
    };

    /// <summary>Der Job galt nur für Geräte, die es nicht mehr gibt.</summary>
    private bool Gone(JobEntity j) => j.Rules.Count == 0 && !j.Devices.Exists(service.Book.Devices.ContainsKey);

    /// <summary>Wann ein Job wieder läuft.</summary>
    /// <param name="State">at = zu einem Termin. Sonst sagt <paramref name="Text"/>, warum es keinen gibt.</param>
    private sealed record Next(string State, string Text, long? At = null);

    private Next NextOf(JobEntity j, IReadOnlyCollection<JobDevice> devices, bool ran)
    {
        if (!j.Enabled) return j.CancelledUtc is null ? new("off", "Ausgeschaltet") : new("cancelled", "Abgebrochen");
        if (devices.Count == 0) return new("empty", Gone(j) ? "Seine Geräte gibt es nicht mehr" : "Keine passenden Geräte");
        if (j.Schedule == JobPlan.Device) return new("device", "Bei jedem neuen Gerät");
        if (j.Schedule == JobPlan.None) return j.AtBoot ? new("boot", "Nach dem nächsten Systemstart") : new("hand", "Nur von Hand");
        var now = time.GetUtcNow();
        // Ohne „ab Systemstart“ hängt der Termin nur an der Zeitzone.
        var next = (j is { Schedule: JobPlan.Every, FromBoot: true } ? devices.Select(d => JobPlan.Next(j, d.Zone, now, d.Boot)) : devices.Select(d => d.Zone).DistinctBy(z => z.Id).Select(z => JobPlan.Next(j, z, now, null))).Where(x => x is not null).Min();
        if (next is not null) return new("at", "", Ms(next));
        if (j.Schedule == JobPlan.Once) return ran ? new("done", "Erledigt") : new("missed", "Termin vorbei, nie gelaufen");
        return new("boot", "Nach dem nächsten Systemstart");
    }

    // ---------- Liste ----------

    private static bool Ran(IEnumerable<RunLine> runs) => runs.Any(r => r.Open || r.Started is not null || r.State is JobRunEntity.Ok or JobRunEntity.Skipped);

    /// <summary>Alle Jobs mit dem Stand ihrer letzten Läufe.</summary>
    public async Task<IActionResult> OnGetJobsAsync(CancellationToken ct)
    {
        var v = await ViewerAsync(ct);
        var last = (await LastAsync(null, null, ct)).Values.ToLookup(r => r.Job);
        var targets = await TargetsAsync(v.Access, ct);
        return new JsonResult(new
        {
            ok = true, manage = v.Access.HasAny(Permissions.JobsManageEdit), run = v.Access.HasAny(Permissions.JobsRunStart), kinds = JobKinds.All.Select(k => new { k.Key, k.Label, k.Short }),
            rows = v.Book.Jobs.Values.Where(v.Sees).OrderBy(j => j.Name, StringComparer.CurrentCultureIgnoreCase).Select(j => Row(v, j, [.. last[j.Id]], targets)),
        });
    }

    /// <summary>Alle Zuweisungen, leer ohne das Recht, sie zu sehen.</summary>
    private async Task<Dictionary<Guid, AssignmentTarget>?> TargetsAsync(EffectiveAccess access, CancellationToken ct) => access.HasAny(Permissions.AssignmentsView) ? (await AssignmentTargets.LoadAsync(db, ct)).ToDictionary(t => t.Id) : null;

    private sealed record Counts(int Total, int Open, int Ok, int Warn, int Bad, int Expired, int Cancelled, int Skipped);

    private object Row(Viewer v, JobEntity j, IReadOnlyList<RunLine> last, Dictionary<Guid, AssignmentTarget>? targets)
    {
        var (devices, hits) = (v.Of(j), v.Book.Of(j.Id));
        var mine = last.Where(r => hits.ContainsKey(r.Device) && v.Sees(r.Device)).ToList();
        int Of(params string[] states) => mine.Count(r => states.Contains(r.State));
        return new
        {
            j.Id, name = new Raw(j.Name), description = new Raw(j.Description), j.Enabled, j.Kind, kindText = JobRules.KindText(j), plan = JobPlan.Text(j), repeating = JobPlan.Repeating(j), single = JobRules.ForOne(j),
            device = JobRules.ForOne(j) ? new Raw(j.Devices.Select(d => v.Book.Devices.GetValueOrDefault(d)?.Name).FirstOrDefault() ?? Texts.Say("Gelöschtes Gerät")) : null, deviceId = JobRules.OnlyOne(j) && v.Book.Devices.ContainsKey(j.Devices[0]) ? j.Devices[0] : (Guid?)null, extra = j.Devices.Count,
            assignments = j.Rules.Select(r => new { id = r, name = new Raw(targets is null ? "" : targets.GetValueOrDefault(r)?.Name ?? Texts.Say("Gelöschte Zuweisung")), href = targets?.GetValueOrDefault(r)?.Href, active = targets?.GetValueOrDefault(r)?.Active != false }),
            counts = new Counts(devices.Count, Of(JobRunEntity.Waiting, JobRunEntity.Running), Of(JobRunEntity.Ok), Of(JobRunEntity.Warning), Of(JobRunEntity.Failed), Of(JobRunEntity.Expired), Of(JobRunEntity.Cancelled), Of(JobRunEntity.Skipped)),
            failed = mine.Count(r => r.Failed), next = NextOf(j, devices, Ran(last)), last = Ms(last.Count == 0 ? null : last.Max(r => (DateTimeOffset?)r.Slot)), manage = v.Manages(j), run = devices.Any(d => v.Runs(j, d)),
        };
    }

    // ---------- Ein Job ----------

    /// <summary>Alles zu einem Job: Übersicht, Geräte mit ihrem letzten Lauf und, was im Formular steht.</summary>
    public async Task<IActionResult> OnGetJobAsync(Guid id, CancellationToken ct)
    {
        var v = await ViewerAsync(ct);
        if (!v.Book.Jobs.TryGetValue(id, out var j) || !v.Sees(j)) return Answer(false, NoJob);
        var (last, now) = ((await LastAsync(id, null, ct)).Values.Where(r => v.Sees(r.Device)).ToDictionary(r => r.Device), time.GetUtcNow());
        var counts = await db.JobRuns.AsNoTracking().Where(r => r.JobId == id).GroupBy(r => r.AgentId).Select(g => new { g.Key, N = g.Count(), First = g.Min(r => r.SlotUtc) }).ToDictionaryAsync(g => g.Key, ct);
        var (hits, devices, targets, manage) = (v.Book.Of(id), v.Of(j), await TargetsAsync(v.Access, ct), v.Manages(j));
        var all = devices.Concat(last.Keys.Where(d => !hits.ContainsKey(d)).Select(d => v.Book.Devices[d]));
        var next = NextOf(j, devices, Ran(last.Values));
        return new JsonResult(new
        {
            ok = true, job = Row(v, j, [.. last.Values], targets), what = new { text = JobRules.What(j), script = JobRules.Options(j).Script is { } script ? new Raw(script) : null },
            first = Ms(counts.Where(c => v.Sees(c.Key)).Select(c => (DateTimeOffset?)c.Value.First).Min()),
            boot = j.AtBoot ? $"Ja, {JobSettings.DelayText(j.BootDelay ?? settings.BootDelay)} nach dem Start" : "Nein",
            catchUp = j.Schedule is JobPlan.None or JobPlan.Device ? "" : j.CatchUp == 0 ? "Werden nicht nachgeholt" : $"Werden bis zu {JobPlan.Span(j.CatchUp)} lang nachgeholt",
            hits = devices.Count, unfit = v.Book.Unfit.GetValueOrDefault(id),
            holidays = j.Holidays.Length > 0 ? JobRules.Label(JobHolidays.Modes, j.Holidays) : "", secure = j.Secure.Length > 0 ? JobRules.Label(JobRules.Secures, j.Secure) : "", waves = JobWaves.Of(j)?.Text ?? "",
            alarm = j.Alarm switch { JobRules.Critical => "Alarm als kritisch", JobRules.Warning => "Alarm als Warnung", _ => "Kein Alarm" } + (j.RetryMinutes > 0 ? $", neuer Versuch nach {JobPlan.Span(j.RetryMinutes)}" : ""),
            warnAlarm = j.WarnAlarm switch { JobRules.Critical => "Alarm als kritisch", JobRules.Warning => "Alarm als Warnung", _ => "Kein Alarm" },
            created = Ms(j.CreatedUtc), createdBy = new Raw(j.CreatedBy), updated = Ms(j.UpdatedUtc), updatedBy = new Raw(j.UpdatedBy), cancelled = Ms(j.CancelledUtc), cancelledBy = j.CancelledBy is { } who ? new Raw(who) : null,
            notice = next.State == "missed" ? new { title = "Der geplante Zeitpunkt ist vorbei, der Job ist aber nie gelaufen.", text = "Entweder war kein passendes Gerät erreichbar, oder Bastion lief zu der Zeit nicht. Wähl einen neuen Zeitpunkt oder führ den Job von Hand aus.", action = "Neuen Zeitpunkt wählen" }
                : next.State == "empty" && Gone(j) ? new { title = "Seine Geräte gibt es nicht mehr", text = "Der Job läuft nirgends mehr. Gib ihm ein anderes Gerät oder lösche ihn.", action = "Bearbeiten" }
                : next.State == "empty" ? new { title = "Der Job trifft kein Gerät.", text = v.Book.Unfit.GetValueOrDefault(id) > 0 ? "Auf den Geräten aus der Zuweisung geht diese Art nicht. Wähl eine andere Zuweisung." : "Zu seiner Zuweisung passt gerade keins. Sobald eins passt, läuft er dort von selbst.", action = "Zuweisung ändern" } : null,
            devices = all.OrderBy(d => d.CustomerName, StringComparer.CurrentCultureIgnoreCase).ThenBy(d => d.SiteName, StringComparer.CurrentCultureIgnoreCase).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Select(d => new
            {
                id = d.Id, name = new Raw(d.Name), customer = new Raw(d.CustomerName), site = new Raw(d.SiteName), d.Type, online = tracker.IsConnected(d.Id), zone = new Raw(d.Zone.Id), assigned = hits.ContainsKey(d.Id), run = v.Runs(j, d),
                last = last.GetValueOrDefault(d.Id) is { } r ? Shown(v, r, now) : null, runs = counts.GetValueOrDefault(d.Id)?.N ?? 0,
            }),
            form = manage ? Input(j) : null,
        });
    }

    private object Shown(Viewer v, RunLine r, DateTimeOffset now)
    {
        var (job, device) = (v.Book.Jobs.GetValueOrDefault(r.Job), v.Book.Devices.GetValueOrDefault(r.Device));
        return new
        {
            r.Id, job = r.Job, jobName = new Raw(job?.Name ?? ""), kind = job?.Kind, kindText = job is null ? "" : JobRules.KindText(job), device = r.Device, deviceName = new Raw(device?.Name ?? ""), customer = new Raw(device?.CustomerName ?? ""), customerId = device?.Customer, site = new Raw(device?.SiteName ?? ""),
            zone = new Raw(device?.Zone.Id ?? ""), r.State, stateText = r.State == JobRunEntity.Waiting && service.Held(r.Id) ? "Wartet auf anderen Job" : StateText(r.State), stateName = StateText(r.State), r.Occasion, occasionText = JobRules.Label(JobRules.Occasions, r.Occasion), by = new Raw(r.By), slot = Ms(r.Slot), started = Ms(r.Started), finished = Ms(r.Finished), r.Late, message = Words(r, now), output = new Raw(FirstLine(r)), r.Code, exit = r.Code is { } exit && job is not null && (job.Kind == JobKinds.Cmd || JobKinds.IsScript(job.Kind)) ? new Raw(InstallCauses.Show(exit)) : null,
            acked = r.Acked is null ? null : new { at = Ms(r.Acked), by = new Raw(r.AckedBy ?? ""), note = new Raw(r.AckNote ?? "") },
            run = job is not null && device is not null && v.Runs(job, device), ack = device is not null && r.State is JobRunEntity.Failed or JobRunEntity.Warning && r.Acked is null && v.Access.Has(Permissions.JobsRunConfirm, device!.Customer),
        };
    }

    // ---------- Alle Läufe ----------

    /// <summary>Läufe, neueste zuerst.</summary>
    /// <param name="job">Nur dieser Job.</param>
    /// <param name="device">Nur dieses Gerät.</param>
    /// <param name="days">So viele Tage zurück, ohne Angabe 7. Mit Job und Gerät zusammen zählt ohne Angabe alles.</param>
    public async Task<IActionResult> OnGetRunsAsync(Guid? job, Guid? device, int? days, CancellationToken ct)
    {
        var (v, now) = (await ViewerAsync(ct), time.GetUtcNow());
        var back = Math.Clamp(days ?? (job is not null && device is not null ? MaxDays : 7), 1, MaxDays);
        var since = now.AddDays(-back);
        var visible = v.Book.Devices.Values.Where(v.Sees).Select(d => d.Id).ToHashSet();
        var runs = db.JobRuns.AsNoTracking().Where(r => (job == null || r.JobId == job) && (device == null || r.AgentId == device) && r.CreatedUtc >= since);
        if (!v.Access.HasGlobal(Permissions.JobsView)) runs = runs.Where(r => visible.Contains(r.AgentId));
        var found = await runs.OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Take(MaxRuns + 1).Select(Line).ToListAsync(ct);
        return new JsonResult(new { ok = true, days = back, more = found.Count > MaxRuns, rows = found.Take(MaxRuns).Where(r => visible.Contains(r.Device) && v.Book.Jobs.ContainsKey(r.Job)).Select(r => Shown(v, r, now)) });
    }

    private async Task<(JobRunEntity Run, JobEntity Job, JobDevice Device)?> FindAsync(Viewer v, Guid id, bool track, CancellationToken ct)
        => await (track ? db.JobRuns : db.JobRuns.AsNoTracking()).FirstOrDefaultAsync(r => r.Id == id, ct) is { } run && v.Book.Jobs.TryGetValue(run.JobId, out var job) && v.Book.Devices.TryGetValue(run.AgentId, out var device) && v.Sees(device) ? (run, job, device) : null;

    /// <summary>Ein Lauf mit Ursache, Ausgaben und Ablauf.</summary>
    public async Task<IActionResult> OnGetRunAsync(Guid id, CancellationToken ct)
    {
        var v = await ViewerAsync(ct);
        if (await FindAsync(v, id, false, ct) is not { } f) return Answer(false, NoRun);
        var (run, cause) = (f.Run, JobCauses.Of(f.Job, f.Run));
        var alarm = await db.JobAlarms.AsNoTracking().Where(a => a.JobId == run.JobId && a.AgentId == run.AgentId && a.EndedUtc == null).Select(a => new { a.Level, a.StartedUtc }).FirstOrDefaultAsync(ct);
        var older = await db.JobRuns.AsNoTracking().Where(r => r.JobId == run.JobId && r.AgentId == run.AgentId && r.CreatedUtc < run.CreatedUtc && r.AckUtc == null && (r.State == JobRunEntity.Failed || r.State == JobRunEntity.Warning)).CountAsync(ct);
        return new JsonResult(new
        {
            ok = true, run = Shown(v, Line.Compile()(run), time.GetUtcNow()), seconds = run is { StartedUtc: { } from, FinishedUtc: { } to } ? (int?)(int)(to - from).TotalSeconds : null, code = run.Code is { } c ? new Raw(InstallCauses.Show(c)) : null, cause = cause?.Text, hint = cause?.Advice,
            rows = Finished(f.Job, run)?.Select(r => new { name = new Raw(r.Name), r.State, r.Text }), output = new Raw(Finished(f.Job, run) is null ? run.Output : Library.ScriptResults.Split(run.Output).Text), errors = new Raw(run.Errors), log = new Raw(run.Log), alarm = alarm is null ? null : new { alarm.Level, since = Ms(alarm.StartedUtc) }, older, cancel = run.Open && v.Access.Has(Permissions.JobsRunCancel, f.Device.Customer),
            enabled = f.Job.Enabled, manage = v.Manages(f.Job), devices = v.Of(f.Job).Count,
        });
    }

    /// <summary>Was eine fertige Aktion im Einzelnen getan hat, sonst null.</summary>
    private static List<Bastion.Server.Baselines.BaselineService.Row>? Finished(JobEntity job, JobRunEntity run)
        => job.Kind == JobKinds.Block && Bastion.Server.Baselines.BaselineService.Rows(Library.ScriptResults.DataOf(Library.ScriptResults.Split(run.Output).Root)) is { Count: > 0 } rows ? rows : null;

    /// <summary>Alles zu einem Lauf als Textdatei.</summary>
    public async Task<IActionResult> OnGetRunTextAsync(Guid id, CancellationToken ct)
    {
        var v = await ViewerAsync(ct);
        if (await FindAsync(v, id, false, ct) is not { } f) return NotFound();
        var (run, zone, text) = (f.Run, f.Device.Zone, new System.Text.StringBuilder("\ufeff"));
        string At(DateTimeOffset? at) => at is { } t ? $"{TimeZoneInfo.ConvertTime(t, zone):dd.MM.yyyy HH:mm:ss} ({zone.Id})" : "–";
        void Say(string name, string? value) { if (!string.IsNullOrWhiteSpace(value)) text.Append(Texts.Say(name)).Append(": ").Append(value).Append("\r\n"); }
        void Block(string name, string? value) { if (!string.IsNullOrWhiteSpace(value)) text.Append("\r\n").Append(Texts.Say(name)).Append("\r\n").Append(value.ReplaceLineEndings("\r\n").TrimEnd()).Append("\r\n"); }
        Say("Job", f.Job.Name);
        Say("Art", Texts.Say(JobRules.KindText(f.Job)));
        Say("Gerät", f.Device.Name);
        Say("Kunde", $"{f.Device.CustomerName}, {f.Device.SiteName}");
        Say("Status", Texts.Say(StateText(run.State)));
        Say("Geplant für", At(run.SlotUtc));
        Say("Begonnen", At(run.StartedUtc));
        Say("Abgeschlossen", At(run.FinishedUtc));
        Say("Auslöser", Texts.Say(JobRules.Label(JobRules.Occasions, run.Occasion)) + (run.By.Length > 0 ? $", {run.By}" : ""));
        Say(f.Job is { } j && (j.Kind == JobKinds.Cmd || JobKinds.IsScript(j.Kind)) ? "Exit-Code" : "Fehlercode", run.Code is { } code ? InstallCauses.Show(code) : null);
        if (run.AckUtc is { } acked) Say("Erledigt", $"{At(acked)}, {run.AckBy}{(run.AckNote is { } note ? $": {note}" : "")}");
        Block("Meldung", Texts.Say(run.Message));
        if (JobCauses.Of(f.Job, run) is { } cause) { Block("Ursache", Texts.Say(cause.Text)); Block("Was hilft", Texts.Say(cause.Advice ?? "")); }
        Block("Fehlerausgabe", run.Errors);
        Block("Ausgabe", run.Output);
        Block("Ablauf", run.Log);
        var name = string.Concat($"{f.Job.Name}-{f.Device.Name}".Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-'));
        return File(System.Text.Encoding.UTF8.GetBytes(text.ToString()), "text/plain; charset=utf-8", $"job-{name}-{TimeZoneInfo.ConvertTime(run.SlotUtc, zone):yyyy-MM-dd-HHmm}.txt");
    }

    // ---------- Am Gerät ----------

    /// <summary>Alle Jobs eines Geräts. Die Läufe dazu liefert <see cref="OnGetRunsAsync"/>.</summary>
    public async Task<IActionResult> OnGetDeviceAsync(Guid device, CancellationToken ct)
    {
        var v = await ViewerAsync(ct);
        // Ohne einen einzigen Job kennt der Stand auch keine Geräte.
        var d = v.Book.Devices.GetValueOrDefault(device) ?? (await JobBook.DevicesAsync(db, zones, db.Agents.Where(a => a.Id == device), ct)).GetValueOrDefault(device);
        if (d is null || !v.Sees(d)) return Answer(false, "Dieses Gerät gibt es nicht mehr.");
        var (last, now) = (await LastAsync(null, device, ct), time.GetUtcNow());
        // „Einmal je Gerät“ bleibt erledigt, auch wenn der Lauf aus dem Verlauf gelöscht ist.
        var gone = (await JobService.Everything(db).Where(r => r.AgentId == device && r.Removed && r.Occasion == JobRunEntity.ByDevice).Select(r => r.JobId).ToListAsync(ct)).ToHashSet();
        return new JsonResult(new
        {
            ok = true, zone = new Raw(d.Zone.Id), create = v.Access.Has(Permissions.JobsManageEdit, d.Customer), forget = v.Access.Has(Permissions.JobsManageHistory, d.Customer),
            rows = v.Book.For(device).Concat(v.Book.Jobs.Values.Where(j => JobRules.OnlyOne(j) && j.Devices[0] == device)).DistinctBy(j => j.Id).OrderBy(j => j.Name, StringComparer.CurrentCultureIgnoreCase).Select(j => new
            {
                j.Id, name = new Raw(j.Name), j.Kind, kindText = JobRules.KindText(j), what = JobRules.What(j), plan = JobPlan.Text(j), repeating = JobPlan.Repeating(j), j.Enabled, cancelled = Ms(j.CancelledUtc), own = JobRules.OnlyOne(j),
                via = v.Book.Of(j.Id).GetValueOrDefault(device)?.Select(s => new { name = new Raw(v.Access.HasAny(Permissions.AssignmentsView) ? s.Name : ""), href = v.Access.HasAny(Permissions.AssignmentsView) ? s.Href : null }),
                next = NextOf(j, [d], last.TryGetValue((j.Id, device), out var r) && Ran([r]) || gone.Contains(j.Id)), last = r is null ? null : Shown(v, r, now), manage = v.Manages(j), run = v.Runs(j, d),
            }),
        });
    }
}
