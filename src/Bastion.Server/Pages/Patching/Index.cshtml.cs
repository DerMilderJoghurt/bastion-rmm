using System.Globalization;
using System.Text;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Pages.Audit;
using Bastion.Server.Patching;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Patching;

/// <summary>
/// Patchmanagement (ab 0.98.0), zurzeit für Windows-Updates. Die Reiter zeichnet patching.js, das auch die Karte „Geltende Patch-Regeln“ am Gerät füllt.
/// Ansehen darf, wer Updates sieht, und nur die eigenen Geräte. Richtlinien, Sperr-Regeln und Kategorien gelten für alle Kunden und brauchen ein eigenes Recht.
/// </summary>
[RequirePermission(Permissions.Any.UpdatesView)]
[HandlerPermission(Permissions.UpdatesView, "Updates", "History", "Device", "Export")]
[HandlerPermission(Permissions.UpdatesViewRules, "Policies", "Blocks", "Categories", "Control")]
public sealed partial class IndexModel(BastionDbContext db, UserAccess userAccess, PatchService patching, AgentConnectionTracker tracker, AuditLog audit, TimeProvider time) : PageModel
{
    public const int MaxHistory = 5000, MaxHistoryDays = 365, MaxPlan = 2000;
    public static readonly IReadOnlyList<(string Key, string Label, string Icon)> Tabs =
    [
        ("categories", "Kategorie", "M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 13h7v7h-7z"),
        ("pending", "Ausstehende Updates", "M12 3v11M7 10l5 5 5-5M4 20h16"),
        ("policies", "Richtlinien", "M12 3l8 4v5c0 5-3.5 8-8 9-4.5-1-8-4-8-9V7zM9 12l2 2 4-4"),
        ("manual", "Manuelle Installation", "M8 13V5a2 2 0 0 1 4 0v6l6 1.500a2 2 0 0 1 1.500 2.300L18.500 21H10l-5-6a1.700 1.700 0 0 1 3-2z"),
        ("blocks", "Updates sperren", "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM5.700 5.700l12.600 12.600"),
        ("history", "History", "M12 21a9 9 0 1 0-8.500-6M3 20v-5h5M12 8v5l3 2"),
        ("control", "Update-Steuerung", "M4 7h10M18 7h2M4 17h2M10 17h10M14 7a2 2 0 1 0 4 0 2 2 0 0 0-4 0zM6 17a2 2 0 1 0 4 0 2 2 0 0 0-4 0z"),
    ];

    /// <summary>Welches Recht ein Reiter braucht (ab 0.107.0).</summary>
    public static string RightOf(string tab) => tab is "pending" or "manual" or "history" ? Permissions.UpdatesView : Permissions.UpdatesViewRules;
    /// <summary>Die Reiter, die dieser Benutzer sehen darf.</summary>
    public IReadOnlyList<(string Key, string Label, string Icon)> Shown { get; private set; } = [];
    public string Tab { get; private set; } = "pending";
    public bool CanManage { get; private set; }
    public bool CanPlan { get; private set; }

    private string By => User.FindFirst("bastion:display")?.Value ?? User.Identity?.Name ?? "";
    private static JsonResult Answer(bool ok, string message, Guid? id = null) => new(new { ok, message = Texts.Say(message), id });
    private static JsonResult Denied(string right) => new(new { ok = false, message = Texts.Say($"Dafür fehlt das Recht „{Permissions.LabelOf(right)}“.") }) { StatusCode = StatusCodes.Status403Forbidden };
    private async Task<bool> MayAsync(string right, CancellationToken ct) => (await userAccess.GetAsync(ct)).HasGlobal(right);

    public async Task<IActionResult> OnGetAsync(string? tab, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        Shown = [.. Tabs.Where(t => access.HasAny(RightOf(t.Key)))];
        // Wer hier nichts sehen darf, hat ein Recht an den Programmpaketen.
        if (Shown.Count == 0) return RedirectToPage("/Patching/Packages");
        if (Tabs.Any(t => t.Key == tab)) Tab = tab!;
        else if (Shown.All(t => t.Key != Tab)) Tab = Shown[0].Key;
        if (Shown.All(t => t.Key != Tab)) return Forbid();
        // Was „ändern“ heißt, hängt am Reiter: Richtlinien, Kategorien oder Sperren (auch aus der Liste der Updates heraus).
        var change = Tab switch { "policies" => Permissions.PatchingManagePolicies, "categories" => Permissions.PatchingManageCategories, _ => Permissions.PatchingManageBlocks };
        (CanManage, CanPlan) = (access.HasGlobal(change), access.HasAny(Permissions.Any.UpdatesInstall));
        return Page();
    }

    // ---------- Geräte ----------

    /// <param name="Tags">Eigene und geerbte.</param>
    /// <param name="CustomerTags">Tags des Kunden selbst.</param>
    /// <param name="Zone">Zeitzone des Geräts, danach richten sich alle Termine.</param>
    /// <param name="CanRestart">Darf der Benutzer das Gerät neu starten?</param>
    public sealed record DeviceRow(Guid Id, [property: AsIs] string Name, string Type, [property: AsIs] string? Customer, Guid? CustomerId, [property: AsIs] IReadOnlyList<string> Tags, [property: AsIs] IReadOnlyList<string> CustomerTags,
        bool Online, long? LastSeen, [property: AsIs] string Zone, bool CanPlan, bool CanRestart);

    private static long Ms(DateTimeOffset at) => at.ToUnixTimeMilliseconds();
    private static long? Ms(DateTimeOffset? at) => at?.ToUnixTimeMilliseconds();

    private async Task<List<PatchDevice>> VisibleAsync(EffectiveAccess access, Guid? only, CancellationToken ct)
        => [.. (await patching.DevicesAsync(db, UserAccess.FilterDevices(db.Agents, access, Permissions.UpdatesView).Where(a => only == null || a.Id == only), ct)).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)];

    private async Task<List<DeviceRow>> RowsAsync(IReadOnlyCollection<PatchDevice> devices, EffectiveAccess access, CancellationToken ct)
    {
        var ids = devices.Select(d => d.Id).ToList();
        var own = await db.Agents.AsNoTracking().Where(a => ids.Contains(a.Id)).Select(a => new { a.Id, a.Tags }).ToDictionaryAsync(a => a.Id, a => a.Tags, ct);
        var inherited = await TagInheritance.LoadAsync(db, "device", ids, ct);
        var customers = await db.Customers.AsNoTracking().Select(c => new { c.Id, c.Tags }).ToDictionaryAsync(c => c.Id, c => c.Tags, ct);
        return [.. devices.Select(d => new DeviceRow(d.Id, d.Name, d.Type, d.Customer is null ? null : d.CustomerName, d.Customer, TagInheritance.Join(own.GetValueOrDefault(d.Id), inherited[d.Id].Select(t => t.Name)), d.Customer is { } c ? [.. customers.GetValueOrDefault(c) ?? []] : [],
            tracker.IsConnected(d.Id), Ms(d.LastSeen), d.Zone.Id, access.Has(Permissions.Any.UpdatesInstall, d.Customer), access.Has(Permissions.DevicesPowerRestart, d.Customer)))];
    }

    // ---------- Ausstehende Updates ----------

    /// <summary>Ein Update, das jemand eingeplant hat.</summary>
    /// <param name="At">null = mit dem nächsten Termin der Richtlinie.</param>
    /// <param name="State">planned oder sent.</param>
    public sealed record PlanRow(Guid Id, string Mode, long? At, string? Restart, string State, [property: AsIs] string By, long Created);

    /// <param name="Severity">Eigene Bewertung der Kategorie, sonst die von Microsoft, sonst der Standard der Kategorie.</param>
    /// <param name="SeverityFrom">Welche der drei es war.</param>
    /// <param name="Effect">allow, manual, ignore, blocked oder none.</param>
    /// <param name="From">Nur bei allow: ab dann ist es freigegeben, null = sofort.</param>
    /// <param name="Next">Nächster Termin laut Richtlinie.</param>
    /// <param name="Planned">Der früheste Termin aus Richtlinie und eigenem Plan.</param>
    /// <param name="Waiting">Der Termin ist da, aber das Gerät ist nicht erreichbar.</param>
    /// <param name="Running">Wird gerade installiert.</param>
    /// <param name="Rule">Sperr-Regel, die entschieden hat.</param>
    /// <param name="Optional">Windows bietet es nur zur Auswahl an, es zählt nicht als ausstehend.</param>
    /// <param name="DriverClass">Nur bei Treibern: Klasse, die Windows nennt, zum Beispiel Net oder Firmware.</param>
    public sealed record UpdateRow(Guid Device, [property: AsIs] string Id, [property: AsIs] string Title, [property: AsIs] string? Kb, string Severity, string SeverityText, string SeverityFrom, [property: AsIs] IReadOnlyList<string> Categories, long? Size, bool Reboot, long? Date,
        string Effect, long? From, Guid? Policy, long? Next, PlanRow? Plan, long? Planned, bool Waiting, bool Running, Guid? Rule, bool Optional, [property: AsIs] string? DriverClass);

    private sealed record Pending(List<DeviceRow> Devices, List<UpdateRow> Updates, PatchBook Book);

    private async Task<Pending> PendingAsync(Guid? only, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var (book, now) = (patching.Book, time.GetUtcNow());
        var devices = await VisibleAsync(access, only, ct);
        var ids = devices.Select(d => d.Id).ToList();
        var plans = (await db.PatchPlans.AsNoTracking().Where(p => (p.State == PatchPlanEntity.Planned || p.State == PatchPlanEntity.Sent) && ids.Contains(p.AgentId)).OrderBy(p => p.CreatedUtc).ToListAsync(ct)).ToLookup(p => (p.AgentId, p.UpdateId.ToLowerInvariant()));
        var running = (await db.PatchRuns.AsNoTracking().Where(r => r.State == PatchRunEntity.Running && ids.Contains(r.AgentId)).SelectMany(r => r.Items.Where(i => i.State == PatchRunEntity.Running).Select(i => new { r.AgentId, i.UpdateId })).ToListAsync(ct)).Select(x => (x.AgentId, x.UpdateId.ToLowerInvariant())).ToHashSet();
        // Der Durchgang steht schon bereit, das Gerät war nur noch nicht da.
        var due = (await db.PatchRuns.AsNoTracking().Where(r => r.State == PatchRunEntity.Sending && r.PolicyId != null && ids.Contains(r.AgentId)).SelectMany(r => r.Items.Select(i => new { r.AgentId, i.UpdateId, r.SlotUtc })).ToListAsync(ct)).ToLookup(x => (x.AgentId, x.UpdateId.ToLowerInvariant()), x => (DateTimeOffset?)x.SlotUtc);
        List<UpdateRow> list = [];
        foreach (var d in devices)
        {
            var policy = book.Winner(d.Id)?.Policy;
            var online = tracker.IsConnected(d.Id);
            foreach (var u in d.Updates.DistinctBy(u => u.Id, StringComparer.OrdinalIgnoreCase))
            {
                var key = (d.Id, u.Id.ToLowerInvariant());
                var v = book.Decide(d, u);
                var next = policy is null ? null : PatchRules.PlannedFor(policy, v, d.Zone, now, d.Boot);
                var plan = plans[key].LastOrDefault();
                var at = plan is null ? null : plan.Mode == PatchRules.Policy && plan.DueUtc is null ? policy?.Mode != PatchRules.Patch ? null : policy.Schedule == PatchRules.Now ? now : Timetable.Next(policy, d.Zone, now, d.Boot) : plan.DueUtc;
                var first = new[] { next, at, due[key].Min() }.OfType<DateTimeOffset>().Select(x => (DateTimeOffset?)x).Min();
                list.Add(new(d.Id, u.Id, u.Title, u.Kb, v.Severity, PatchRules.Label(PatchRules.Severities, v.Severity), PatchRules.Label(PatchRules.Sources, v.Source), [.. book.CategoriesOf(u).Select(c => Said(c, c.Name)).DefaultIfEmpty(u.Category ?? "").Where(c => c.Length > 0)], Updates.UpdateSizes.Known(u).SizeBytes, u.RebootRequired, Ms(u.Date),
                    v.Effect, Ms(v.From), policy?.Id, Ms(next), plan is null ? null : new(plan.Id, plan.Mode, Ms(at), plan.Restart, plan.State, plan.CreatedBy, Ms(plan.CreatedUtc)), Ms(first), !online && first <= now, running.Contains(key), v.Block?.Id, u.Optional == true, u.DriverClass));
            }
        }
        var seen = list.Select(u => u.Device).ToHashSet();
        return new(await RowsAsync(devices.FindAll(d => seen.Contains(d.Id)), access, ct), list, book);
    }

    /// <summary>Alle ausstehenden Windows-Updates mit dem, was laut Richtlinie, Sperr-Regel oder Plan damit passiert.</summary>
    /// <param name="device">Nur dieses Gerät.</param>
    public async Task<IActionResult> OnGetUpdatesAsync(Guid? device, CancellationToken ct)
    {
        var p = await PendingAsync(device, ct);
        var targets = (await userAccess.GetAsync(ct)).HasAny(Permissions.AssignmentsView) ? await AssignmentTargets.LoadAsync(db, ct) : [];
        var used = p.Updates.Select(u => u.Policy).OfType<Guid>().ToHashSet();
        var rules = p.Updates.Select(u => u.Rule).OfType<Guid>().ToHashSet();
        return new JsonResult(new
        {
            ok = true, devices = p.Devices, updates = p.Updates,
            policies = p.Book.Policies.Where(x => used.Contains(x.Id)).Select(Brief),
            choices = p.Book.Policies.Where(x => x is { Enabled: true, Mode: PatchRules.Patch }).Select(x => new { x.Id, name = new Raw(x.Name), schedule = PatchRules.ScheduleText(x), assignments = targets.Where(t => x.Rules.Contains(t.Id)).Select(t => new Raw(t.Name)) }),
            rules = p.Book.Blocks.Where(b => rules.Contains(b.Id)).Select(b => new { b.Id, name = new Raw(b.Name), text = CriterionText(b), effect = b.Effect, scope = b.CustomerId is not null ? "Kunde" : b.RuleId is not null ? "Zuweisung" : "Global" }),
        });
    }

    /// <summary>Text eines Benutzers, den Bastion nicht übersetzt.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(RawText))]
    internal sealed record Raw(string Text);
    private sealed class RawText : System.Text.Json.Serialization.JsonConverter<Raw>
    {
        public override Raw Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) => new(reader.GetString() ?? "");
        public override void Write(System.Text.Json.Utf8JsonWriter writer, Raw value, System.Text.Json.JsonSerializerOptions options) => writer.WriteStringValue(value.Text);
    }

    private static object Brief(PatchPolicyEntity p) => new { p.Id, name = new Raw(p.Name), p.Enabled, p.Mode, p.Restart, schedule = PatchRules.Text(p) };

    // ---------- Einplanen ----------

    private static List<string> Split(string? list) => [.. (list ?? "").Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <param name="items">„Id des Geräts:Id des Updates“, mit Komma getrennt.</param>
    /// <param name="mode">now = sofort, policy = mit dem nächsten Termin der Richtlinie, time = zu <paramref name="at"/>.</param>
    /// <param name="policy">Mit mode = policy: Termin und Neustart dieser Richtlinie gelten für alle Updates. Leer = die, die am Gerät gilt.</param>
    /// <param name="at">Zeitpunkt in der Ortszeit des Geräts.</param>
    /// <param name="restart">never, needed = wenn Windows es verlangt, oder always.</param>
    public async Task<IActionResult> OnPostPlanAsync(string? items, string? mode, Guid? policy, DateTime? at, string? restart, CancellationToken ct)
    {
        mode ??= PatchRules.Now; restart ??= PatchRules.Never;
        if (mode is not (PatchRules.Now or PatchRules.Policy or PatchRules.Time)) return Answer(false, "Diesen Zeitpunkt gibt es nicht.");
        if (restart is not (PatchRules.Never or PatchRules.Needed or PatchRules.Always)) return Answer(false, "Dieses Verhalten beim Neustart gibt es nicht.");
        if (mode == PatchRules.Time && at is null) return Answer(false, "Bitte einen Zeitpunkt angeben.");
        var wanted = Split(items).Select(x => x.Split(':', 2)).Where(x => x.Length == 2 && Guid.TryParse(x[0], out _)).Select(x => (Agent: Guid.Parse(x[0]), Update: x[1].ToLowerInvariant())).Distinct().ToList();
        if (wanted.Count == 0) return Answer(false, "Bitte mindestens ein Update auswählen.");
        if (wanted.Count > MaxPlan) return Answer(false, $"Mehr als {MaxPlan} Updates gehen nicht auf einmal.");
        var access = await userAccess.GetAsync(ct);
        var ids = wanted.Select(w => w.Agent).Distinct().ToList();
        var devices = (await patching.DevicesAsync(db, UserAccess.FilterDevices(db.Agents, access, mode == PatchRules.Now ? Permissions.UpdatesInstallNow : Permissions.UpdatesInstallPlan).Where(a => ids.Contains(a.Id)), ct)).ToDictionary(d => d.Id);
        if (devices.Count != ids.Count) return Forbid();
        if (restart != PatchRules.Never && mode != PatchRules.Policy && devices.Values.Any(d => !access.Has(Permissions.DevicesPowerRestart, d.Customer))) return Answer(false, "Für den Neustart fehlt das Recht, diese Geräte neu zu starten.");
        var (book, now) = (patching.Book, time.GetUtcNow());
        var chosen = mode == PatchRules.Policy && policy is not null ? book.Policies.FirstOrDefault(p => p.Id == policy) : null;
        if (mode == PatchRules.Policy && policy is not null)
        {
            if (chosen is not { Enabled: true, Mode: PatchRules.Patch }) return Answer(false, "Diese Richtlinie ist ausgeschaltet oder installiert keine Updates.");
            if (chosen.Restart != PatchRules.Never && devices.Values.Any(d => book.Winner(d.Id)?.Policy.Id != chosen.Id && !access.Has(Permissions.DevicesPowerRestart, d.Customer))) return Answer(false, "Für den Neustart fehlt das Recht, diese Geräte neu zu starten.");
        }
        int blocked = 0, without = 0, gone = 0;
        List<PatchPlanEntity> fresh = [];
        foreach (var (agent, update) in wanted)
        {
            var d = devices[agent];
            if (d.Updates.FirstOrDefault(u => u.Id.Equals(update, StringComparison.OrdinalIgnoreCase)) is not { } u) { gone++; continue; }
            if (book.Decide(d, u).Effect == PatchRules.Blocked) { blocked++; continue; }
            // Gilt die Richtlinie am Gerät ohnehin, läuft das Update in ihrem Durchgang mit. Sonst zählt nur ihr nächster Termin.
            var own = book.Winner(agent)?.Policy;
            var borrowed = chosen is not null && own?.Id != chosen.Id ? chosen : null;
            if (mode == PatchRules.Policy && borrowed is null && own?.Mode != PatchRules.Patch) { without++; continue; }
            DateTimeOffset? due = mode switch { PatchRules.Now => now, PatchRules.Time => ScheduleZones.ToUtc(at!.Value, d.Zone), _ => borrowed is null ? null : borrowed.Schedule == PatchRules.Now ? now : Timetable.Next(borrowed, d.Zone, now, d.Boot) };
            if (mode == PatchRules.Time && due < now.AddMinutes(-1)) return Answer(false, "Der Zeitpunkt liegt in der Vergangenheit.");
            fresh.Add(new() { Id = Guid.CreateVersion7(), AgentId = agent, UpdateId = u.Id, Title = u.Title.Length > 300 ? u.Title[..300] : u.Title, Kb = u.Kb, Mode = mode, DueUtc = due, Restart = (mode == PatchRules.Policy ? borrowed?.Restart ?? PatchRules.Never : restart) is var after && after == PatchRules.Never ? null : after, CreatedUtc = now, CreatedBy = By });
        }
        if (fresh.Count == 0)
            return Answer(false, blocked > 0 ? PatchGuard.Refusal : without > 0 ? "Für diese Geräte gilt keine Richtlinie, die Updates installiert. Wähle einen anderen Zeitpunkt." : "Diese Updates stehen nicht mehr aus.");
        // Ein neuer Plan ersetzt den alten.
        var agents = fresh.Select(p => p.AgentId).Distinct().ToList();
        var keys = fresh.Select(p => (p.AgentId, p.UpdateId.ToLowerInvariant())).ToHashSet();
        db.PatchPlans.RemoveRange((await db.PatchPlans.Where(p => p.State == PatchPlanEntity.Planned && agents.Contains(p.AgentId)).ToListAsync(ct)).Where(p => keys.Contains((p.AgentId, p.UpdateId.ToLowerInvariant()))));
        db.PatchPlans.AddRange(fresh);
        await db.SaveChangesAsync(ct);
        var entities = await db.Agents.AsNoTracking().Where(a => agents.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        foreach (var g in fresh.GroupBy(p => p.AgentId))
        {
            var when = mode switch { PatchRules.Now => "sofort", PatchRules.Policy => chosen is null ? "mit dem nächsten Termin der Richtlinie" : $"mit dem nächsten Termin der Richtlinie „{chosen.Name}“", _ => $"am {at:dd.MM.yyyy, HH:mm}" };
            await audit.WriteAsync("updates.plan", entities[g.Key], $"{PatchService.Names([.. g.Select(p => new PatchItemEntity { Title = p.Title, Kb = p.Kb })])}: {when}{(restart == PatchRules.Never || mode == PatchRules.Policy ? "" : restart == PatchRules.Always ? ", danach Neustart" : ", danach Neustart, wenn Windows es verlangt")}", ct);
        }
        await patching.ChangedAsync(db);
        List<string> notes = [Texts.Say(fresh.Count == 1 ? "1 Update eingeplant." : $"{fresh.Count} Updates eingeplant.")];
        if (blocked > 0) notes.Add(Texts.Say(blocked == 1 ? "1 Update ist gesperrt und bleibt weg." : $"{blocked} Updates sind gesperrt und bleiben weg."));
        if (without > 0) notes.Add(Texts.Say(without == 1 ? "Für 1 Update gilt am Gerät keine Richtlinie, es bleibt weg." : $"Für {without} Updates gilt am Gerät keine Richtlinie, sie bleiben weg."));
        if (gone > 0) notes.Add(Texts.Say(gone == 1 ? "1 Update steht nicht mehr aus." : $"{gone} Updates stehen nicht mehr aus."));
        var offline = agents.Count(a => !tracker.IsConnected(a));
        if (mode == PatchRules.Now && offline > 0) notes.Add(Texts.Say(offline == 1 ? "1 Gerät ist offline, dort geht es los, sobald es wieder da ist (höchstens 24 Stunden lang)." : $"{offline} Geräte sind offline, dort geht es los, sobald sie wieder da sind (höchstens 24 Stunden lang)."));
        return new JsonResult(new { ok = true, message = string.Join(' ', notes), planned = fresh.Count });
    }

    /// <summary>Sagt eingeplante Updates ab. Was schon läuft, läuft weiter.</summary>
    /// <param name="ids">Kennungen der Pläne, mit Komma getrennt.</param>
    public async Task<IActionResult> OnPostUnplanAsync(string? ids, CancellationToken ct)
    {
        var wanted = Split(ids).Select(x => Guid.TryParse(x, out var g) ? g : default).Where(g => g != default).ToList();
        var access = await userAccess.GetAsync(ct);
        var may = UserAccess.FilterDevices(db.Agents, access, Permissions.UpdatesInstallPlan).Select(a => a.Id);
        var plans = await db.PatchPlans.Where(p => wanted.Contains(p.Id) && p.State == PatchPlanEntity.Planned && may.Contains(p.AgentId)).ToListAsync(ct);
        if (plans.Count == 0) return Answer(false, "Dazu gibt es keinen offenen Plan mehr.");
        db.PatchPlans.RemoveRange(plans);
        await db.SaveChangesAsync(ct);
        var agents = plans.Select(p => p.AgentId).Distinct().ToList();
        var entities = await db.Agents.AsNoTracking().Where(a => agents.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        foreach (var g in plans.GroupBy(p => p.AgentId)) await audit.WriteAsync("updates.unplan", entities[g.Key], PatchService.Names([.. g.Select(p => new PatchItemEntity { Title = p.Title, Kb = p.Kb })]), ct);
        return Answer(true, plans.Count == 1 ? "Plan abgesagt." : $"{plans.Count} Pläne abgesagt.");
    }

    // ---------- Kategorien ----------

    /// <param name="Severity">auto = so wie Microsoft das einzelne Update bewertet.</param>
    /// <param name="Fallback">Bei auto: gilt für Updates, denen Microsoft keinen Schweregrad gibt.</param>
    /// <param name="Own">Diese Kategorie legt Bastion selbst an. Hier zählt nie der Schweregrad von Microsoft, auto gibt es nicht.</param>
    public sealed record CategoryRow(Guid Id, [property: AsIs] string Name, [property: AsIs] string Description, string Kind, string KindText, string Severity, string SeverityText, string Fallback, string FallbackText, int Days, int Updates, bool Own);

    /// <summary>Namen aus Windows bleiben, wie sie sind. Die vier Kategorien, die Bastion selbst anlegt, stehen in der Sprache der Oberfläche da.</summary>
    private static string Said(PatchCategoryEntity c, string text) => PatchRules.Standing.Any(s => s.Id == c.CategoryId && (s.Name == text || s.Description == text)) ? Texts.Say(text) : text;

    private static string SeverityText(string severity) => severity == PatchRules.Auto ? "Wie Microsoft" : PatchRules.Label(PatchRules.Severities, severity);

    public async Task<IActionResult> OnGetCategoriesAsync(CancellationToken ct)
    {
        var book = patching.Book;
        var count = (await VisibleAsync(await userAccess.GetAsync(ct), null, ct)).SelectMany(d => d.Updates).DistinctBy(u => u.Id).SelectMany(book.CategoriesOf).CountBy(c => c.Id).ToDictionary();
        return new JsonResult(new
        {
            ok = true,
            rows = (await db.PatchCategories.AsNoTracking().ToListAsync(ct)).OrderBy(c => c.Type == "UpdateClassification" ? 0 : 1).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(c => new CategoryRow(c.Id, Said(c, c.Name), Said(c, c.Description), c.Type, c.Type switch { "UpdateClassification" => "Klassifizierung", "ProductFamily" => "Produktfamilie", "Company" => "Hersteller", "Product" => "Produkt", _ => "Kategorie" }, c.Severity, SeverityText(c.Severity), PatchRules.DefaultSeverity(c.CategoryId, c.Name), SeverityText(PatchRules.DefaultSeverity(c.CategoryId, c.Name)), c.DelayDays, count.GetValueOrDefault(c.Id), PatchRules.StandingOf(c.CategoryId, c.Name) is not null)),
        });
    }

    /// <param name="severity">auto, other, low, moderate, important oder critical. Leer = bleibt.</param>
    /// <param name="days">So viele Tage nach dem Erscheinen gibt eine Richtlinie Updates daraus frühestens frei. Leer = bleibt.</param>
    public async Task<IActionResult> OnPostCategoryAsync(Guid category, string? severity, int? days, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PatchingManageCategories, ct)) return Denied(Permissions.PatchingManageCategories);
        if (await db.PatchCategories.FirstOrDefaultAsync(c => c.Id == category, ct) is not { } c) return Answer(false, "Diese Kategorie gibt es nicht mehr.");
        if (severity is not null and not PatchRules.Auto && PatchRules.Severities.All(s => s.Key != severity)) return Answer(false, "Diesen Schweregrad gibt es nicht.");
        if (severity == PatchRules.Auto && PatchRules.StandingOf(c.CategoryId, c.Name) is not null) return Answer(false, "Diese Kategorie braucht einen eigenen Schweregrad. „Wie Microsoft“ gibt es hier nicht.");
        if (days is < 0 or > PatchRules.MaxDays) return Answer(false, $"Die Verzögerung liegt zwischen 0 und {PatchRules.MaxDays} Tagen.");
        (c.Severity, c.DelayDays) = (severity ?? c.Severity, days ?? c.DelayDays);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("patch.category", c.Name, $"{SeverityText(c.Severity)}, {(c.DelayDays == 1 ? "1 Tag" : $"{c.DelayDays} Tage")} Verzögerung", ct);
        await patching.ChangedAsync(db);
        return Answer(true, "Kategorie gespeichert.", c.Id);
    }

    // ---------- History ----------

    /// <param name="State">ok, partial = Windows hat es installiert, dabei aber Fehler gemeldet, failed, running, undelivered, gone = war schon installiert oder wird nicht mehr angeboten, again = Windows meldete Erfolg, bietet es nach dem Neustart aber wieder an.</param>
    /// <param name="Client">So nennt Windows das Programm, das die Installation angestoßen hat.</param>
    /// <param name="Kind">policy, manual oder own = nicht über Bastion.</param>
    /// <param name="Occasion">Nur bei Richtlinien: „Nachgeholt“ oder „Nach Neustart“, leer = zur Uhrzeit.</param>
    /// <param name="Job">Auftrag am Gerät, damit lässt sich das Protokoll öffnen.</param>
    /// <param name="Run">Wie der ganze Durchgang ausging, zu dem das Update gehört: ok, partial = ein Teil ist fehlgeschlagen, failed, running oder undelivered. Leer = nicht über Bastion.</param>
    public sealed record HistoryRow(Guid Agent, [property: AsIs] string Device, string Type, [property: AsIs] string? Customer, Guid? CustomerId, [property: AsIs] IReadOnlyList<string> CustomerTags, [property: AsIs] string? Policy, [property: AsIs] string Title, [property: AsIs] string? Kb, [property: AsIs] string UpdateId,
        string State, string StateText, string Trigger, string TriggerText, [property: AsIs] string? Client, string? Cause, string? Advice, [property: AsIs] string? Code, string? Restart, string Kind, string KindText, string? Occasion, long At, string? Job, bool Minor, string? Run = null, string? RunText = null);

    private static readonly IReadOnlyList<(string Key, string Label)> Kinds = [("policy", "Richtlinie"), ("manual", "Manuell"), ("own", "Nicht über Bastion")];
    public static readonly IReadOnlyList<(string Key, string Label)> States = [("ok", "Erfolgreich"), (PatchRunEntity.Partial, "Teilweise fehlgeschlagen"), ("failed", "Fehlgeschlagen"), ("running", "In Bearbeitung"), ("undelivered", "Nicht zugestellt"), (PatchItemEntity.Gone, "Nicht mehr nötig"), (PatchItemEntity.Again, "Steht wieder aus")];

    private static int? CodeOf(string? reason)
        => reason is null ? null : reason.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? uint.TryParse(reason.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex) ? unchecked((int)hex) : null
            : long.TryParse(reason, CultureInfo.InvariantCulture, out var n) ? unchecked((int)n) : null;

    private static (string? Cause, string? Advice) CauseOf(int? code, string? message)
    {
        var key = InstallCauses.Find("windows", code, null, message, null);
        if (key != InstallCauses.Unknown && InstallCauses.All.GetValueOrDefault(key) is { } known) return (known.Text, known.Advice);
        return (string.IsNullOrWhiteSpace(message) ? InstallCauses.All[InstallCauses.Unknown].Text : message, null);
    }

    internal const string AgainAdvice = "Entweder hat Windows es beim Neustart zurückgenommen, oder jemand hat es wieder entfernt. Installiere es noch einmal. Kommt es wieder zurück, prüfe am Gerät den freien Speicherplatz und den Updateverlauf von Windows. Oft hilft dort „DISM /Online /Cleanup-Image /RestoreHealth“ und danach „sfc /scannow“.";

    private static string? RestartText(PatchRunEntity r) => r.RestartState switch
    {
        PatchRunEntity.RestartDue => "Neustart steht an", PatchRunEntity.RestartAsked => "Der Benutzer wird nach dem Neustart gefragt",
        PatchRunEntity.RestartDone => r.Restart is PatchRules.NeededOff or PatchRules.AlwaysOff ? "Danach heruntergefahren" : "Danach neu gestartet",
        PatchRunEntity.RestartFailed => "Neustart fehlgeschlagen", PatchRunEntity.RestartLate => "Neustart entfallen, es war zu spät", _ => null,
    };

    private async Task<(List<HistoryRow> Rows, bool More)> HistoryAsync(DateTimeOffset from, DateTimeOffset to, Guid? only, bool minor, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var now = time.GetUtcNow();
        var devices = (await VisibleAsync(access, only, ct)).ToDictionary(d => d.Id);
        var tags = await db.Customers.AsNoTracking().Select(c => new { c.Id, c.Tags }).ToDictionaryAsync(c => c.Id, c => c.Tags, ct);
        var ids = devices.Keys.ToList();
        var runs = await db.PatchRuns.AsNoTracking().Include(r => r.Items).Where(r => ids.Contains(r.AgentId) && r.StartedUtc >= from && r.StartedUtc <= to).OrderByDescending(r => r.StartedUtc).Take(MaxHistory).ToListAsync(ct);
        var events = await db.UpdateEvents.AsNoTracking().Where(e => e.Source == "windows" && ids.Contains(e.AgentId) && e.AtUtc >= from && e.AtUtc <= to && (minor || !e.Minor)).OrderByDescending(e => e.AtUtc).Take(MaxHistory + 1).ToListAsync(ct);
        var covered = runs.Where(r => r.JobId is not null).SelectMany(r => r.Items.Where(i => i.State != PatchItemEntity.Gone).Select(i => (Key: (r.AgentId, i.UpdateId.ToLowerInvariant()), Start: r.StartedUtc.AddMinutes(-2), End: (r.FinishedUtc ?? now).AddMinutes(15)))).ToLookup(x => x.Key);
        List<HistoryRow> rows = [];
        HistoryRow Row(Guid agent, string? policy, string title, string? kb, string update, string state, string trigger, string? client, int? code, string? message, string? restart, string kind, DateTimeOffset at, string? job, bool small, string? occasion = null, string? run = null)
        {
            var d = devices[agent];
            var (cause, advice) = state is "failed" ? CauseOf(code, message) : state == PatchItemEntity.Again ? (message, AgainAdvice) : (state is "undelivered" or PatchRunEntity.Partial or PatchItemEntity.Gone ? message : null, null);
            return new(agent, d.Name, d.Type, d.Customer is null ? null : d.CustomerName, d.Customer, d.Customer is { } c ? [.. tags.GetValueOrDefault(c) ?? []] : [], policy, title, kb, update, state, PatchRules.Label(States, state), trigger, PatchRules.Label(PatchRules.Triggers, trigger), client,
                cause, advice, code is { } n && state is "failed" or PatchRunEntity.Partial ? InstallCauses.Show(n) : null, restart, kind, PatchRules.Label(Kinds, kind), PatchRules.Occasions.FirstOrDefault(o => o.Key == occasion).Label, Ms(at), job, small, run, run is null ? null : PatchRules.Label(States, run));
        }
        foreach (var r in runs)
            foreach (var i in r.Items)
                rows.Add(Row(r.AgentId, r.PolicyId is null ? null : r.By, i.Title, i.Kb, i.UpdateId, i.State is PatchRunEntity.Ok or PatchRunEntity.Partial or PatchRunEntity.Failed or PatchRunEntity.Undelivered or PatchItemEntity.Gone or PatchItemEntity.Again ? i.State : "running", "bastion", r.PolicyId is null ? r.By : null, i.Code, i.Message, i.State == PatchItemEntity.Gone ? null : RestartText(r), r.PolicyId is null ? "manual" : "policy", i.AtUtc, r.JobId, false, r.Occasion, i.State == PatchItemEntity.Again ? null : r.State == PatchRunEntity.Sending ? "running" : r.State));
        foreach (var e in events.Where(e => !covered[(e.AgentId, e.UpdateId.ToLowerInvariant())].Any(x => e.AtUtc >= x.Start && e.AtUtc <= x.End)))
        {
            var trigger = PatchRules.Trigger(e.Client, e.Minor, e.Title);
            rows.Add(Row(e.AgentId, null, e.Title, e.Kb, e.UpdateId, !e.Ok ? "failed" : e.Reason is null ? "ok" : PatchRunEntity.Partial, trigger, e.Client, CodeOf(e.Reason) is not 0 and var code ? code : null, e is { Ok: true, Reason: not null } ? PatchService.PartialText : null, null, trigger == "bastion" ? "manual" : "own", e.AtUtc, null, e.Minor));
        }
        return ([.. rows.OrderByDescending(r => r.At).Take(MaxHistory)], rows.Count > MaxHistory || events.Count > MaxHistory);
    }

    private (DateTimeOffset From, DateTimeOffset To) Span(DateTime? from, DateTime? to)
    {
        var now = time.GetUtcNow();
        var start = from is { } f ? ScheduleZones.ToUtc(f.Date, TimeZoneInfo.Local) : now.AddDays(-30);
        return (start < now.AddDays(-MaxHistoryDays) ? now.AddDays(-MaxHistoryDays) : start, to is { } t ? ScheduleZones.ToUtc(t.Date.AddDays(1), TimeZoneInfo.Local) : now.AddDays(1));
    }

    /// <summary>Was installiert wurde, über Bastion oder auf anderem Weg.</summary>
    /// <param name="from">Erster Tag, leer = die letzten 30 Tage.</param>
    /// <param name="to">Letzter Tag, leer = heute.</param>
    /// <param name="minor">true = auch Virensignaturen und Store-Apps.</param>
    /// <param name="device">Nur dieses Gerät.</param>
    public async Task<IActionResult> OnGetHistoryAsync(DateTime? from, DateTime? to, bool? minor, Guid? device, CancellationToken ct)
    {
        var (start, end) = Span(from, to);
        var (rows, more) = await HistoryAsync(start, end, device, minor == true, ct);
        return new JsonResult(new { ok = true, rows, more, max = MaxHistory });
    }

    // ---------- Update-Steuerung ----------

    /// <param name="State">policy, paused, windows oder none.</param>
    /// <param name="PausedUntil">Bis dahin pausiert die Richtlinie. Leer = ohne Ende oder nicht pausiert.</param>
    public sealed record ControlRow(Guid Id, [property: AsIs] string Device, string Type, bool Server, [property: AsIs] string? Customer, Guid? CustomerId, [property: AsIs] IReadOnlyList<string> CustomerTags, string State, string Reason, Guid? PolicyId, [property: AsIs] string? Policy, bool Wsus, bool Online, long? LastSeen, long? PausedUntil);

    private async Task<List<ControlRow>> ControlAsync(CancellationToken ct)
    {
        var devices = await VisibleAsync(await userAccess.GetAsync(ct), null, ct);
        var tags = await db.Customers.AsNoTracking().Select(c => new { c.Id, c.Tags }).ToDictionaryAsync(c => c.Id, c => c.Tags, ct);
        return [.. devices.Select(d =>
        {
            var policy = patching.Book.Winner(d.Id)?.Policy;
            var (state, reason) = PatchRules.Control(policy, patching.Book.Holds(d), d.Health?.WindowsUpdate, d.Health?.UpdatesHeld, d.Health?.Wsus, d.Capable);
            return new ControlRow(d.Id, d.Name, d.Type, d.Type == "Server", d.Customer is null ? null : d.CustomerName, d.Customer, d.Customer is { } c ? [.. tags.GetValueOrDefault(c) ?? []] : [], state, reason, policy?.Id, policy?.Name, d.Health?.Wsus == true, tracker.IsConnected(d.Id), Ms(d.LastSeen), Ms(policy?.PausedUntilUtc));
        }).OrderBy(r => r.State switch { PatchRules.None => 0, PatchRules.Paused => 1, PatchRules.Policy => 2, _ => 3 })];
    }

    /// <summary>Wer die Windows-Updates auf jedem Gerät installiert: Bastion, Windows selbst oder niemand.</summary>
    public async Task<IActionResult> OnGetControlAsync(CancellationToken ct) => new JsonResult(new { ok = true, rows = await ControlAsync(ct) });

    // ---------- Am Gerät ----------

    /// <summary>Eigener Typ, weil nur einzelne Felder übersetzt werden, keine Listen von Texten.</summary>
    public sealed record Extra(string Text);

    private static IReadOnlyList<Extra> Extras(PatchPolicyEntity p) => [.. PatchRules.Extras(p).Select(x => new Extra(x))];

    /// <summary>Welche Richtlinien ein Gerät treffen, welche davon gewinnt und was für seine ausstehenden Updates gilt.</summary>
    public async Task<IActionResult> OnGetDeviceAsync(Guid device, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if ((await VisibleAsync(access, device, ct)).FirstOrDefault() is not { } d) return NotFound();
        var book = patching.Book;
        var (winner, now) = (book.Winner(device), time.GetUtcNow());
        var (state, reason) = PatchRules.Control(winner?.Policy, book.Holds(d), d.Health?.WindowsUpdate, d.Health?.UpdatesHeld, d.Health?.Wsus, d.Capable);
        var names = access.HasAny(Permissions.AssignmentsView);
        var p = await PendingAsync(device, ct);
        var hits = book.Hits.GetValueOrDefault(device) ?? [];
        // Auch Zuweisungen ohne Patch-Richtlinie, damit klar ist, warum sie hier nichts bewirken.
        var without = names && await HttpContext.RequestServices.GetRequiredService<AssignmentReview>().ForDeviceAsync(device, ct) is { } all
            ? all.List.Where(a => a is { Applies: true, Active: true } && !hits.Any(h => h.Href.StartsWith(a.Href, StringComparison.Ordinal))).ToList() : [];
        return new JsonResult(new
        {
            ok = true, state, reason, advice = state == PatchRules.None ? PatchRules.Advice(d.Health?.WindowsUpdate) : null, pausedUntil = Ms(winner?.Policy.PausedUntilUtc), zone = d.Zone.Id, manage = access.HasGlobal(Permissions.PatchingManagePolicies),
            rules = hits.Select(h => new
            {
                id = (Guid?)h.Policy.Id, name = new Raw(h.Policy.Name), priority = (int?)h.Policy.Priority, assignment = names ? new Raw(h.Assignment) : null, href = names ? h.Href : null,
                status = !h.Policy.Enabled ? "off" : h.Policy.Id == winner?.Policy.Id ? "wins" : "loses", text = !h.Policy.Enabled ? "Deaktiviert" : h.Policy.Id == winner?.Policy.Id ? "Gewinnt" : "Überstimmt",
                schedule = PatchRules.Text(h.Policy), extras = Extras(h.Policy),
            }).Concat(without.Select(a => new
            {
                id = (Guid?)null, name = new Raw(""), priority = (int?)null, assignment = (Raw?)new Raw(a.Name), href = (string?)a.Href, status = "none", text = "Nicht konfiguriert", schedule = "", extras = (IReadOnlyList<Extra>)[],
            })),
            next = winner?.Policy is { Mode: PatchRules.Patch } w ? Ms(Timetable.Next(w, d.Zone, now, d.Boot)) : null,
            updates = p.Updates,
            blocks = book.BlocksFor(device, d.Customer).Select(b => new { b.Id, name = new Raw(b.Name), text = CriterionText(b), effect = b.Effect, scope = b.CustomerId is not null ? "Kunde" : b.RuleId is not null ? "Zuweisung" : "Global" }),
        });
    }

    // ---------- Export ----------

    /// <param name="what">updates, history oder control.</param>
    public async Task<IActionResult> OnGetExportAsync(string? what, DateTime? from, DateTime? to, bool? minor, CancellationToken ct)
    {
        var csv = new StringBuilder("\ufeff");
        void Line(params string?[] cells) => csv.AppendJoin(';', cells.Select(AuditPage.Csv)).Append("\r\n");
        static string At(long? ms, string? zone = null) => ms is { } m ? TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(m), zone is null ? TimeZoneInfo.Local : TimeZoneInfo.FindSystemTimeZoneById(zone)).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : "";
        switch (what)
        {
            case "history":
                Line("Zeitpunkt", "Kunde", "Geräteklasse", "Gerät", "Richtlinie", "Update", "KB", "Status", "Auslöser", "Details", "Code", "Art der Installation", "Durchgang");
                var (start, end) = Span(from, to);
                foreach (var r in (await HistoryAsync(start, end, null, minor == true, ct)).Rows)
                    Line(At(r.At), r.Customer, r.Type, r.Device, r.Policy, r.Title, r.Kb, r.StateText, r.TriggerText, r.Cause ?? r.Restart, r.Code, r.Occasion is null ? r.KindText : $"{r.KindText}, {r.Occasion}", r.RunText);
                break;
            case "control":
                Line("Gerät", "Kunde", "Geräteklasse", "Zustand", "Grund", "Richtlinie", "Zuletzt gesehen");
                foreach (var r in await ControlAsync(ct)) Line(r.Device, r.Customer, r.Type, StateText(r.State), r.Reason, r.Policy, At(r.LastSeen));
                break;
            default:
                what = "updates";
                Line("Gerät", "Geräteklasse", "Kunde", "Update", "KB", "Schweregrad", "Kategorien", "Größe in Bytes", "Neustart", "Regel", "Entscheidung", "Geplant für", "Optional");
                var p = await PendingAsync(null, ct);
                var devices = p.Devices.ToDictionary(d => d.Id);
                foreach (var u in p.Updates)
                {
                    var d = devices[u.Device];
                    Line(d.Name, d.Type, d.Customer, u.Title, u.Kb, u.SeverityText, string.Join(", ", u.Categories), u.Size?.ToString(CultureInfo.InvariantCulture), u.Reboot ? "möglich" : "", p.Book.Policies.FirstOrDefault(x => x.Id == u.Policy)?.Name ?? "Nicht konfiguriert",
                        u.Effect switch { PatchRules.Allow => "Automatisch", PatchRules.Manual => "Manuell", PatchRules.Ignore => "Ignoriert", PatchRules.Blocked => "Gesperrt", _ => "" }, At(u.Planned, d.Zone), u.Optional ? "ja" : "");
                }
                break;
        }
        return File(Encoding.UTF8.GetBytes(csv.ToString()), "text/csv; charset=utf-8", $"windows-{what}-{DateTime.Now:yyyy-MM-dd}.csv");
    }

    private static string StateText(string state) => state switch { PatchRules.Policy => "Per Richtlinie gesteuert", PatchRules.Paused => "Pausiert", PatchRules.Windows => "Von Windows aktualisiert", _ => "Ohne Updates" };
}
