using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Languages;
using Bastion.Server.Notifications;
using Bastion.Server.OwnPackages;
using Bastion.Server.OwnPackages.Storage;
using Bastion.Server.Patching;
using Bastion.Server.Upkeep;
using Bastion.Server.Upkeep.Updater;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using static Bastion.Server.Pages.Patching.IndexModel;

namespace Bastion.Server.Pages.Settings;

/// <summary>Reiter „Wartung“ (ab 0.75.0): Bastion sichern, zurückspielen, nach Updates suchen, aktualisieren und neu starten. Ab 0.108.0 auch von selbst und an Speicherorte.</summary>
[RequirePermission(Permissions.SystemMaintainView, global: true, Change = Permissions.SystemMaintainAutomatic)]
public sealed class MaintenanceModel(BastionDbContext db, BackupService backups, BackupPlans plans, BackupStoreService stores, Notifier notifier, UpdateChecks checks, UpdateService updates, UpkeepFolders folders, DemoMode demo, TimeProvider time) : PageModel
{
    public static readonly int[] KeepChoices = [7, 14, 30, 60], OldChoices = [1, 2, 3, 7, 14];

    public IReadOnlyList<BackupRow> Backups { get; private set; } = [];
    public IReadOnlyList<BackupStoreRow> Stores { get; private set; } = [];
    public BackupPlan Plan => plans.Plan;
    public BackupHistory History => plans.History;
    public DateTimeOffset? Next => stores.Next();
    /// <summary>Eingerichtete Wege für den Alarm.</summary>
    public NotifySettings Ways => notifier.Settings;
    [TempData] public string? Message { get; set; }
    [TempData] public bool MessageBad { get; set; }
    public UpdateReport? Report { get; private set; }
    public DockerView Docker { get; private set; } = new(false);
    /// <summary>Wie das letzte Update ausging. Nach zwei Wochen steht es nur noch im Activity Feed.</summary>
    public UpdateState? Update { get; private set; }
    public RestoreResult? Restore { get; private set; }
    public long? Free { get; private set; }
    public bool Busy => backups.Busy;

    /// <summary>Ein Hinweis aus dem Compose-Dateien-Teil gilt, bis das Image dort stimmt. Nachsehen kann Bastion das nicht.</summary>
    private static readonly TimeSpan Shown = TimeSpan.FromDays(14);

    public async Task OnGetAsync(CancellationToken ct)
    {
        if (demo.Enabled)
        {
            (Stores, Backups, Report, Docker) = (await stores.ListAsync(ct), await DemoUpkeep.RowsAsync(stores, time.GetUtcNow(), ct), DemoUpkeep.Report(time.GetUtcNow()), DemoUpkeep.Docker);
            return;
        }
        Stores = await stores.ListAsync(ct);
        Backups = await BackupRow.ListAsync(backups, stores, ct);
        Report = await checks.LastAsync(db, ct);
        Docker = await updates.ViewAsync(ct);
        Free = backups.Free();
        if (updates.State is { Done: true } state && time.GetUtcNow() - state.AtUtc < Shown) Update = state;
        if (UpkeepFolders.Load<RestoreResult>(folders.Result) is { Rollback: false } result && time.GetUtcNow() - result.FinishedUtc < Shown) Restore = result;
    }

    // ---------- Automatische Sicherung (ab 0.108.0) ----------

    private static Raw? Own(string? text) => text is null ? null : new(text);
    private static JsonResult Answer(string? problem, string done) => new(new { ok = problem is null, message = Texts.Say(problem ?? done) });
    private static object Result(StoreTest t) => new { t.Ok, message = Texts.Say(t.Message), help = t.Help is null ? null : Texts.Say(t.Help), t.Fingerprint, t.Trust, t.Free };

    /// <summary>„Heute, 02:03“, „Morgen, 02:00“ oder das Datum.</summary>
    public string When(DateTimeOffset at)
    {
        var (day, today) = (at.ToLocalTime().Date, time.GetUtcNow().ToLocalTime().Date);
        var clock = at.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        return (day - today).Days switch { 0 => $"heute, {clock}", 1 => $"morgen, {clock}", -1 => $"gestern, {clock}", _ => at.ToLocalTime().ToString("dd.MM.yyyy, HH:mm", System.Globalization.CultureInfo.InvariantCulture) };
    }

    /// <summary>Der Zustand eines Speicherorts als Farbe und Wort.</summary>
    public static (string Style, string Text) State(BackupStoreRow r) => !r.Mounted ? ("bad", "Nicht eingebunden") : r.Store.Error is not null ? ("bad", "Nicht erreichbar") : r.Store.TestedUtc is null ? ("outline", "Noch nicht getestet") : ("ok", "Bereit");

    /// <summary>Belegt und frei in einem Satz.</summary>
    public static string Usage(BackupStoreRow r) => (r.Copies == 0 ? "Noch leer" : $"{(r.Copies == 1 ? "1 Sicherung" : $"{r.Copies} Sicherungen")} · {OwnFiles.Size(r.Bytes)}") + (r.Store.FreeBytes is { } free ? $" · {OwnFiles.Size(free)} frei" : "");

    /// <summary>Zeitplan, Aufräumen, Alarm und Speicherorte der automatischen Sicherung. Kennwörter und Schlüssel sind nie dabei, nur ob welche hinterlegt sind.</summary>
    public async Task<IActionResult> OnGetAutomaticAsync(CancellationToken ct)
    {
        var (p, h) = (Plan, History);
        return new JsonResult(new
        {
            ok = true, p.Enabled, p.Schedule, times = p.Times.Select(MaintenanceWindows.TimeText), p.Every, p.Days, text = Texts.Say(p.Text), hasPassword = p.Password is not null, passwordUtc = p.PasswordUtc, p.Cleanup, p.Keep, p.AlarmFailed, p.AlarmOld, p.OldDays,
            nextUtc = Next, lastGoodUtc = h.GoodUtc, lastTriedUtc = h.TriedUtc, error = h.Error is { } e ? Texts.Say(e) : null,
            stores = (await stores.ListAsync(ct)).Select(r => new
            {
                r.Store.Id, name = Own(r.Store.Name), r.Store.Kind, place = Own(r.Settings.Text(r.Store.Kind)), address = Own(r.Settings.Address), server = Own(r.Settings.Server), r.Settings.Port, share = Own(r.Settings.Share), folder = Own(r.Settings.Folder),
                user = Own(r.Settings.User), domain = Own(r.Settings.Domain), region = Own(r.Settings.Region), r.Settings.ByKey, r.Settings.Implicit, fingerprint = Own(r.Settings.Fingerprint), hasSecret = r.Store.Secret is not null,
                r.Copies, r.Bytes, free = r.Store.FreeBytes, r.Mounted, owner = FolderStorage.Owner, tested = r.Store.TestedUtc?.ToUnixTimeMilliseconds(), error = r.Store.Error is { } bad ? Texts.Say(bad) : null,
            }),
        });
    }

    /// <summary>Automatische Sicherung ein- oder ausschalten, dazu Aufräumen und Alarm.</summary>
    /// <param name="enabled">Bastion sichert sich nach dem Zeitplan von selbst.</param>
    /// <param name="cleanup">Alte automatische Sicherungen von selbst löschen, auf dem Server und an jedem Speicherort.</param>
    /// <param name="keep">So viele automatische Sicherungen bleiben je Ort.</param>
    /// <param name="alarmFailed">Melden, wenn eine automatische Sicherung scheitert.</param>
    /// <param name="alarmOld">Melden, wenn die letzte gute Sicherung zu alt ist.</param>
    /// <param name="oldDays">Zu alt ab so vielen Tagen.</param>
    public async Task<IActionResult> OnPostPlanAsync(bool enabled, bool cleanup, int? keep, bool alarmFailed, bool alarmOld, int? oldDays, CancellationToken ct)
    {
        var problem = await stores.PlanAsync(Plan with { Enabled = enabled, Cleanup = cleanup, Keep = keep ?? Plan.Keep, AlarmFailed = alarmFailed, AlarmOld = alarmOld, OldDays = oldDays ?? Plan.OldDays }, ct);
        (Message, MessageBad) = problem is null ? ("Einstellungen gespeichert.", false) : (problem, true);
        return RedirectToPage(new { tab = "sicherungen" });
    }

    /// <summary>Zeitplan der automatischen Sicherung. Die Zeiten gelten in der Zeitzone des Servers.</summary>
    /// <param name="schedule">timed = feste Uhrzeiten, every = in festem Abstand.</param>
    /// <param name="times">Nur mit timed: Uhrzeiten wie 02:00, mehrere mit Komma getrennt.</param>
    /// <param name="every">Nur mit every: Abstand in Minuten.</param>
    /// <param name="days">Wochentage als Summe: Montag 1, Dienstag 2, Mittwoch 4, Donnerstag 8, Freitag 16, Samstag 32, Sonntag 64. 127 = jeden Tag.</param>
    public async Task<IActionResult> OnPostScheduleAsync(string? schedule, string? times, int? every, int? days, CancellationToken ct)
    {
        var list = new List<int>();
        foreach (var t in (times ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!TimeOnly.TryParseExact(t, "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var clock)) return Answer("Bitte gültige Uhrzeiten angeben, zum Beispiel 02:00.", "");
            list.Add(clock.Hour * 60 + clock.Minute);
        }
        var plan = Plan with { Schedule = schedule ?? Plan.Schedule, Times = list.Count > 0 ? list : Plan.Times, Every = every ?? Plan.Every, Days = days ?? Plan.Days };
        return Answer(await stores.PlanAsync(plan, ct), "Zeitplan gespeichert.");
    }

    /// <summary>Hinterlegt das Kennwort für die Sicherungen verschlüsselt. Ohne es lässt sich keine Sicherung öffnen.</summary>
    /// <param name="password">Das Kennwort.</param>
    /// <param name="password2">Dasselbe noch einmal.</param>
    /// <param name="kept">Bestätigt, dass es auch außerhalb von Bastion gespeichert ist.</param>
    public async Task<IActionResult> OnPostPasswordAsync(string? password, string? password2, bool kept, CancellationToken ct) => Answer(await stores.PasswordAsync(password, password2, kept, ct), "Kennwort hinterlegt.");

    private static StoreForm Form(Guid? id, string? kind, string? name, string? address, string? server, int? port, string? share, string? folder, string? user, string? domain, string? region, bool byKey, bool @implicit, string? fingerprint, string? password, string? key, string? passphrase)
        => new(id, kind, name, new(address, server, port, share, folder, user, domain, region, byKey, @implicit, false, fingerprint), new(password, key, passphrase));

    /// <summary>Prüft die Verbindung mit einer Testdatei, ohne etwas zu speichern.</summary>
    public async Task<IActionResult> OnPostStoreTryAsync(Guid? id, string? kind, string? address, string? server, int? port, string? share, string? folder, string? user, string? domain, string? region, bool byKey, bool @implicit, string? fingerprint, string? password, string? key, string? passphrase, CancellationToken ct)
        => new JsonResult(Result(await stores.TestAsync(Form(id, kind, null, address, server, port, share, folder, user, domain, region, byKey, @implicit, fingerprint, password, key, passphrase), ct)));

    /// <summary>Legt einen Speicherort für Sicherungen an oder ändert ihn und prüft gleich die Verbindung.</summary>
    /// <param name="id">Leer = ein neuer.</param>
    /// <param name="kind">s3, smb, nfs, sftp, ftps, webdav oder local. Beim Ändern bleibt die Art.</param>
    public async Task<IActionResult> OnPostStoreSaveAsync(Guid? id, string? kind, string? name, string? address, string? server, int? port, string? share, string? folder, string? user, string? domain, string? region, bool byKey, bool @implicit, string? fingerprint, string? password, string? key, string? passphrase, CancellationToken ct)
    {
        var (problem, saved, test) = await stores.SaveAsync(Form(id, kind, name, address, server, port, share, folder, user, domain, region, byKey, @implicit, fingerprint, password, key, passphrase), ct);
        return problem is not null ? Answer(problem, "") : new JsonResult(new { ok = true, id = saved, message = Texts.Say(test!.Ok ? "Gespeichert. Die Verbindung steht." : "Gespeichert, aber die Verbindung steht noch nicht."), test = Result(test) });
    }

    /// <summary>Prüft einen gespeicherten Speicherort.</summary>
    public async Task<IActionResult> OnPostStoreTestAsync(Guid id, CancellationToken ct) => new JsonResult(Result(await stores.TestAsync(id, ct)));

    /// <summary>Entfernt einen Speicherort aus Bastion. Die Sicherungen dort bleiben liegen.</summary>
    public async Task<IActionResult> OnPostStoreDeleteAsync(Guid id, CancellationToken ct) => Answer(await stores.DeleteAsync(id, ct), "Speicherort entfernt. Die Sicherungen dort bleiben liegen.");
}
