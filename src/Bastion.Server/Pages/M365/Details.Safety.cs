using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Microsoft365;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.M365;

/// <summary>Sicherheit und Alltag (ab 0.116.0): Konto gehackt, Regeln im Posteingang, Sollzustand, Notfall-Admin, das Active Directory dazu, Löschen, Nachverfolgung und Backup.</summary>
public sealed partial class DetailsModel
{
    private static readonly IReadOnlyDictionary<string, M365AdStep> Nowhere = new Dictionary<string, M365AdStep>();

    private async Task<M365User?> UserAsync(Guid user, CancellationToken ct)
        => M365Areas.Read<M365Users>(await db.M365Areas.AsNoTracking().Where(a => a.TenantId == Tenant.Id && a.Kind == M365Areas.Users).Select(a => a.DataJson).FirstOrDefaultAsync(ct)).Users.FirstOrDefault(u => u.Id.Equals(user.ToString(), StringComparison.OrdinalIgnoreCase));

    // ---- Active Directory dazu ----

    /// <summary>Bereitet denselben Schritt im Active Directory für jedes Konto vor, das von dort kommt.</summary>
    /// <param name="must">Ohne das Active Directory geht es gar nicht.</param>
    private async Task<IReadOnlyDictionary<string, M365AdStep>> InDirectoryAsync(IReadOnlyCollection<Guid> users, string op, AdChangeDto change, string? password, bool must, CancellationToken ct)
    {
        var (directory, access) = (Service<M365Directory>(), await userAccess.GetAsync(ct));
        Dictionary<string, M365AdStep> steps = [];
        foreach (var id in users.Take(M365Changes.MostUsers))
        {
            if (await UserAsync(id, ct) is not { Synced: true } user) continue;
            if (await directory.FindAsync(Tenant.CustomerId, user, ct) is { } found) steps[user.Id] = directory.Prepare(found, access, op, change, password);
            else if (must) throw new MicrosoftSetupException("Dieses Konto kommt aus dem Active Directory. Bastion findet es dort nicht, weil auf dem Domänencontroller kein Agent läuft oder er das Verzeichnis noch nicht gelesen hat.");
        }
        return steps;
    }

    /// <summary>Was in Bastion zu einem Benutzer gehört: sein Konto im Active Directory und seine Geräte.</summary>
    public async Task<IActionResult> OnGetLinksAsync(Guid id, Guid user, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.M365View, ct) is { } denied) return denied;
        if (await UserAsync(user, ct) is not { } u) return Answer(false, "Diesen Benutzer kennt Bastion nicht. Lies zuerst neu.");
        var access = await userAccess.GetAsync(ct);
        bool Has(string right) => access.Has(right, Tenant.CustomerId);
        var devices = Has(Permissions.DevicesView) ? await M365Links.DevicesAsync(db, Tenant, u, tracker.IsConnected, ct) : null;
        var found = Has(Permissions.DevicesView) && Has(Permissions.Any.AdView) ? await Service<M365Directory>().FindAsync(Tenant.CustomerId, u, ct) : null;
        object? ad = null;
        if (found is not null)
        {
            var o = found.Item;
            var free = Has(Permissions.AdAdminAccounts) || found.Tree.AdminBy(found.At) is null;
            ad = new
            {
                server = new { id = found.Server.Id, name = found.Server.Hostname, online = found.Online }, id = o.Id, name = o.Name, sam = found.Tree.SamOf(found.At), place = found.Tree.Path(o.Parent), enabled = !o.Is(AdFlags.Disabled), locked = o.Is(AdFlags.Locked), admin = !free,
                passwordSet = When(o.PasswordSet), passwordEnds = When(o.PasswordEnds), lastLogon = When(o.LastLogon), groups = o.Groups?.Count ?? 0,
                can = new { leave = free && Has(Permissions.AdManageLeave), toggle = free && Has(Permissions.AdManageSwitch), password = free && Has(Permissions.AdPasswordReset) },
            };
        }
        return new JsonResult(new { ok = true, ad, devices = devices?.Select(d => new { id = d.Id, name = d.Name, online = d.Online, now = d.Now, owner = d.Owner }) }, Texts.Web);
        static DateTimeOffset? When(long at) => at > 0 ? DateTimeOffset.FromUnixTimeSeconds(at) : null;
    }

    // ---- Konto gehackt ----

    /// <summary>Was ein Angreifer an diesem Konto hinterlassen haben kann, gerade frisch von Microsoft.</summary>
    public Task<IActionResult> OnGetHackedAsync(Guid id, Guid user, CancellationToken ct) => LiveAsync(id, async () => new { ok = true, account = await Changes.InspectAsync(db, Tenant, user.ToString(), ct) }, ct);

    /// <param name="block">Anmeldung sperren.</param>
    /// <param name="signOut">Überall abmelden.</param>
    /// <param name="password">Neues Kennwort, leer = bleibt.</param>
    /// <param name="must">Der Benutzer muss es bei der nächsten Anmeldung ändern.</param>
    /// <param name="mfa">Mehrfaktor zurücksetzen.</param>
    /// <param name="rules">Kennungen der Regeln, die ausgehen, mit Komma getrennt.</param>
    /// <param name="forward">Weiterleitung am Postfach beenden.</param>
    /// <param name="directory">Auch im Active Directory sperren, wenn das Konto von dort kommt.</param>
    public Task<IActionResult> OnPostUserHackedAsync(Guid id, Guid user, bool block, bool signOut, string? password, bool must, bool mfa, string? rules, bool forward, bool directory, CancellationToken ct)
    {
        List<string> off = [.. (rules ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(100)];
        return ManageAsync(id, [Permissions.M365Users, .. password is { Length: > 0 } || mfa ? [Permissions.M365Passwords] : Array.Empty<string>(), .. off.Count > 0 || forward ? [Permissions.M365Mailboxes] : Array.Empty<string>()], async () =>
        {
            if (password is { Length: > 0 }) M365Changes.Password(password);
            var stop = block && directory ? (await InDirectoryAsync([user], AdOps.Disable, new(), null, false, ct)).Values.FirstOrDefault() : null;
            var fresh = password is { Length: > 0 } ? (await InDirectoryAsync([user], AdOps.Password, new(MustChange: must, Unlock: true), password, true, ct)).Values.FirstOrDefault() : null;
            return await Changes.HackedAsync(db, Tenant, user, new(block, signOut, password is { Length: > 0 } ? password : null, must, mfa, off, forward), stop, fresh, Me, ct);
        }, ct);
    }

    // ---- Regeln im Posteingang ----

    /// <param name="rules">Benutzer und Regel mit Doppelpunkt, mehrere mit Komma getrennt.</param>
    /// <param name="delete">true = löschen, false = nur ausschalten.</param>
    public Task<IActionResult> OnPostMailRuleAsync(Guid id, string? rules, bool delete, CancellationToken ct) => ManageAsync(id, [Permissions.M365Mailboxes], () =>
        Changes.RulesAsync(db, Tenant, [.. (rules ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(r => r.Split(':', 2)).Where(r => r.Length == 2).Select(r => (r[0], r[1]))], delete, Me, ct), ct);

    // ---- Löschen ----

    /// <param name="users">Kennungen der Gäste oder gesperrten Konten, mit Komma getrennt.</param>
    public Task<IActionResult> OnPostUserDeleteAsync(Guid id, string? users, CancellationToken ct) => ManageAsync(id, [Permissions.M365Delete], () => Changes.DeleteAsync(db, Tenant, List(users), Me, ct), ct);

    // ---- Sollzustand und Notfall-Admin ----

    /// <summary>Der Sollzustand dieses Microsoft 365: jeder Punkt mit dem, was Bastion gefunden hat.</summary>
    public async Task<IActionResult> OnGetTargetAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.M365View, ct) is { } denied) return denied;
        var settings = M365Target.Settings(Tenant);
        return new JsonResult(new { ok = true, min = settings.MinAdmins, max = settings.MaxAdmins, items = await M365Target.LoadAsync(db, Tenant, ct) }, Texts.Web);
    }

    /// <param name="off">Diese Punkte zählen hier nicht, mit Komma getrennt.</param>
    /// <param name="min">So viele globale Administratoren soll es mindestens geben.</param>
    /// <param name="max">So viele höchstens.</param>
    public async Task<IActionResult> OnPostTargetSaveAsync(Guid id, string? off, int? min, int? max, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.M365Protect, ct) is { } denied) return denied;
        var old = M365Target.Settings(Tenant);
        M365TargetSettings next = new() { Off = [.. off is null ? old.Off : off.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct()], MinAdmins = min ?? old.MinAdmins, MaxAdmins = max ?? old.MaxAdmins };
        if (next.Off.Exists(k => !M365Target.Keys.Contains(k))) return Answer(false, "Diesen Punkt gibt es nicht.");
        if (next.MinAdmins is < 1 or > 50 || next.MaxAdmins < next.MinAdmins || next.MaxAdmins > 50) return Answer(false, "Möglich sind 1 bis 50 Administratoren, höchstens darf nicht kleiner sein als mindestens.");
        List<string> changes = [.. next.Off.Except(old.Off).Select(k => $"zählt nicht mehr: {TitleOf(k)}"), .. old.Off.Except(next.Off).Select(k => $"zählt wieder: {TitleOf(k)}")];
        if ((next.MinAdmins, next.MaxAdmins) != (old.MinAdmins, old.MaxAdmins)) changes.Add($"globale Administratoren: {old.MinAdmins} bis {old.MaxAdmins} → {next.MinAdmins} bis {next.MaxAdmins}");
        if (changes.Count == 0) return Answer(true, "Gespeichert.");
        Tenant.TargetJson = M365Target.Write(next);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("m365.target", Tenant, string.Join(", ", changes), ct);
        clouds.MeasureSoon(id);
        return Answer(true, "Gespeichert.");
        string TitleOf(string key) => M365Target.Judge(null, null, null, [], next).First(i => i.Key == key).Title;
    }

    /// <summary>Ein Konto als Notfall-Admin markieren oder nicht mehr. Meldet es sich an, schlägt Bastion Alarm.</summary>
    /// <param name="on">true = markieren, false = nicht mehr.</param>
    public async Task<IActionResult> OnPostEmergencyAsync(Guid id, Guid user, bool on, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.M365Protect, ct) is { } denied) return denied;
        List<string> marked = [.. M365Target.Emergency(Tenant)];
        var key = user.ToString();
        var known = await UserAsync(user, ct);
        if (on && known is null) return Answer(false, "Diesen Benutzer kennt Bastion nicht. Lies zuerst neu.");
        if (on && marked.Count >= 5 && !marked.Contains(key)) return Answer(false, "Mehr als 5 Notfall-Admins gehen nicht.");
        if (marked.RemoveAll(m => m.Equals(key, StringComparison.OrdinalIgnoreCase)) > 0 == on) return Answer(true, "Gespeichert.");
        if (on) marked.Add(key);
        Tenant.EmergencyJson = M365Target.Write(marked);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(on ? "m365.emergency.on" : "m365.emergency.off", Tenant, known?.Upn ?? key, ct);
        clouds.ReadSoon(id, M365Areas.Guard);
        clouds.MeasureSoon(id);
        return Answer(true, !on ? "Das Konto ist kein Notfall-Admin mehr." : "Markiert. Meldet sich jemand mit diesem Konto an, schlägt Bastion Alarm.");
    }

    // ---- Backup ----

    /// <param name="note">Womit die Postfächer gesichert werden, leer = Bastion soll selbst nachsehen.</param>
    public async Task<IActionResult> OnPostBackupNoteAsync(Guid id, string? note, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.M365Protect, ct) is { } denied) return denied;
        var text = Text(note, 201);
        if (text.Length > 200) return Answer(false, "Der Text darf höchstens 200 Zeichen haben.");
        if (text == Tenant.BackupNote) return Answer(true, "Gespeichert.");
        Tenant.BackupNote = text;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("m365.backup", Tenant, text.Length > 0 ? text : "–", ct);
        clouds.MeasureSoon(id);
        return Answer(true, "Gespeichert.");
    }

    // ---- Mail nicht angekommen? ----

    /// <summary>Verfolgt E-Mails nach. Jede Suche steht im Activity Feed, gespeichert wird davon nichts.</summary>
    /// <param name="sender">Adresse des Absenders.</param>
    /// <param name="recipient">Adresse des Empfängers.</param>
    /// <param name="from">Ab wann, leer = seit zwei Tagen.</param>
    /// <param name="until">Bis wann, leer = bis jetzt.</param>
    public Task<IActionResult> OnGetTraceAsync(Guid id, string? sender, string? recipient, DateTimeOffset? from, DateTimeOffset? until, CancellationToken ct) => TracedAsync(id, async () =>
    {
        var found = await Changes.TraceAsync(Tenant, sender, recipient, from, until, ct);
        await audit.WriteAsync("m365.trace", Tenant, $"{(string.IsNullOrWhiteSpace(sender) ? "*" : sender.Trim())} → {(string.IsNullOrWhiteSpace(recipient) ? "*" : recipient.Trim())}", ct);
        return found;
    }, ct);

    /// <param name="message">Kennung der E-Mail aus der Suche.</param>
    /// <param name="recipient">Adresse des Empfängers.</param>
    public Task<IActionResult> OnGetTraceStepsAsync(Guid id, Guid message, string? recipient, CancellationToken ct) => string.IsNullOrWhiteSpace(recipient) ? Task.FromResult<IActionResult>(BadRequest()) : TracedAsync(id, () => Changes.TraceStepsAsync(Tenant, message, recipient, ct), ct);

    private async Task<IActionResult> TracedAsync(Guid id, Func<Task<object>> read, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.M365Trace, ct) is { } denied) return denied;
        if (demo.Enabled) return Answer(false, DemoMode.Refused);
        Response.Headers.CacheControl = "no-store";
        try { return new JsonResult(await read(), Texts.Web); }
        catch (MicrosoftSetupException e) { return Answer(false, e.Message); }
        catch (M365Exception e) { return Answer(false, M365Changes.Explain(e)); }
    }
}
