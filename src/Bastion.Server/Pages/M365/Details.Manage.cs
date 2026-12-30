using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Microsoft365;
using Bastion.Server.Notifications;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.M365;

/// <summary>
/// Ein Microsoft 365 verwalten (ab 0.116.0): Benutzer, Lizenzen, Gruppen, Postfächer, Geräte und Vorlagen für neue Mitarbeiter. Aufgerufen aus m365-manage.js.
/// Jede Änderung antwortet mit ihren Schritten. Dauert sie länger, fragt die Seite mit „Run“ nach.
/// </summary>
public sealed partial class DetailsModel
{
    private M365Changes Changes => Service<M365Changes>();
    private M365Changes.Actor Me => new(userAccess.UserId, CurrentUser);
    private static List<Guid> List(string? ids) => [.. Picked(ids)];

    private object Rights(EffectiveAccess access)
    {
        bool Has(string right) => access.Has(right, Tenant.CustomerId);
        return new { users = Has(Permissions.M365Users), passwords = Has(Permissions.M365Passwords), licenses = Has(Permissions.M365Licenses), mailboxes = Has(Permissions.M365Mailboxes), intune = Has(Permissions.M365Devices), templates = Has(Permissions.M365Templates), remove = Has(Permissions.M365Delete), directory = Has(Permissions.AdManageSwitch), protect = Has(Permissions.M365Protect), trace = Has(Permissions.M365Trace) };
    }

    private async Task<IActionResult> ManageAsync(Guid id, IReadOnlyList<string> rights, Func<Task<M365RunEntity>> run, CancellationToken ct)
    {
        foreach (var right in rights) if (await AuthorizeAsync(id, right, ct) is { } denied) return denied;
        if (demo.Enabled) return Answer(false, DemoMode.Refused);
        if (!Tenant.Manage) return Answer(false, M365Client.ManageOff);
        try { return new JsonResult(Said(await run()), Texts.Web); }
        catch (MicrosoftSetupException e) { return Answer(false, e.Message); }
    }

    private static object Said(M365RunEntity run) => new { ok = true, run = Row(run) };
    private static object Row(M365RunEntity r) => new { id = r.Id, kind = r.Kind, title = new Patching.IndexModel.Raw(Texts.Say(AuditActions.Describe("m365." + r.Kind)).Replace("Microsoft 365: ", "", StringComparison.Ordinal)), subject = new Patching.IndexModel.Raw(r.Subject), state = new Patching.IndexModel.Raw(r.State), by = r.By, started = r.StartedUtc, finished = r.FinishedUtc, steps = M365Changes.Steps(r) };

    // ---- Nachsehen ----

    /// <summary>Wie weit eine Änderung ist.</summary>
    public async Task<IActionResult> OnGetRunAsync(Guid id, Guid run, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.M365View, ct) is { } denied) return denied;
        return await db.M365Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == run && r.TenantId == id, ct) is { } found ? new JsonResult(Said(found), Texts.Web) : Answer(false, "Diese Änderung gibt es nicht mehr.");
    }

    /// <summary>Die letzten Änderungen, die Bastion hier gemacht hat.</summary>
    public async Task<IActionResult> OnGetRunsAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.M365View, ct) is { } denied) return denied;
        var rows = await db.M365Runs.AsNoTracking().Where(r => r.TenantId == id).OrderByDescending(r => r.StartedUtc).Take(M365Changes.KeepRuns).ToListAsync(ct);
        return new JsonResult(new { ok = true, rows = rows.Select(Row) }, Texts.Web);
    }

    /// <summary>Was sich auswählen lässt: Lizenzen, Gruppen, Domains und Vorlagen.</summary>
    public async Task<IActionResult> OnGetChoicesAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.M365View, ct) is { } denied) return denied;
        var areas = await db.M365Areas.AsNoTracking().Where(a => a.TenantId == id && (a.Kind == M365Areas.Users || a.Kind == M365Areas.Licenses || a.Kind == M365Areas.Domains)).ToDictionaryAsync(a => a.Kind, a => a.DataJson, ct);
        var (users, licenses, domains) = (M365Areas.Read<M365Users>(areas.GetValueOrDefault(M365Areas.Users)), M365Areas.Read<M365Licenses>(areas.GetValueOrDefault(M365Areas.Licenses)), M365Areas.Read<M365Domains>(areas.GetValueOrDefault(M365Areas.Domains)));
        var templates = await db.M365Templates.AsNoTracking().Where(t => t.TenantId == id).OrderBy(t => t.Name).ToListAsync(ct);
        return new JsonResult(new
        {
            ok = true,
            skus = licenses.Skus.Where(s => s.Bought + s.Warning > 0).OrderBy(s => s.Gratis).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Select(s => new { id = s.Id, name = s.Name, free = s.Free, gratis = s.Gratis }),
            // In Gruppen aus dem eigenen Active Directory und in solche mit einer Regel lässt sich niemand einzeln aufnehmen.
            groups = users.Groups.Where(g => g is { Synced: false, Dynamic: false }).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).Select(g => new { id = g.Id, name = g.Name, type = g.Kind, team = g.Team }),
            domains = domains.Domains.Where(d => d.Verified).OrderByDescending(d => d.Name == Tenant.Domain).ThenBy(d => d.Name).Select(d => new Patching.IndexModel.Raw(d.Name)),
            // Das Land steht bei den meisten Konten schon da, das häufigste passt fast immer.
            location = users.Users.Where(u => u.Location is { Length: 2 }).GroupBy(u => u.Location!).OrderByDescending(g => g.Count()).Select(g => new Patching.IndexModel.Raw(g.Key)).FirstOrDefault() ?? new("DE"),
            people = users.Users.Where(u => !u.Guest).Select(u => new { id = u.Id, name = u.Name, upn = u.Upn }),
            templates = templates.Select(t => new { id = t.Id, name = t.Name, data = M365Areas.Read<M365Template>(t.DataJson) }),
        }, Texts.Web);
    }

    /// <summary>Lizenzen, Gruppen und Admin-Rollen eines Benutzers, wie sie gerade bei Microsoft stehen.</summary>
    public async Task<IActionResult> OnGetPersonAsync(Guid id, Guid user, CancellationToken ct) => await LiveAsync(id, async () =>
    {
        var p = await Changes.PersonAsync(Tenant, user.ToString(), ct);
        var groups = await Changes.GroupsOfAsync(Tenant, p.Id, ct);
        return new { ok = true, person = new { id = p.Id, upn = p.Upn, enabled = p.Enabled, synced = p.Synced, admin = p.Roles.Count > 0, roles = p.Roles.Select(r => new Patching.IndexModel.Raw(r)), location = new Patching.IndexModel.Raw(p.Location), licenses = p.Licenses.Select(l => new { id = l.Sku, direct = l.Direct, group = l.Groups.Count > 0 }), groups = groups.Select(g => new { id = g.Id, name = g.Name }) } };
    }, ct);

    /// <summary>Abwesenheit, Weiterleitung und Zugriffe eines Postfachs, wie sie gerade bei Microsoft stehen.</summary>
    /// <param name="user">Anmeldename oder Kennung des Benutzers.</param>
    public async Task<IActionResult> OnGetMailboxAsync(Guid id, string? user, CancellationToken ct) => string.IsNullOrWhiteSpace(user) ? BadRequest() : await LiveAsync(id, async () => new { ok = true, mailbox = await Changes.MailboxAsync(Tenant, user.Trim(), ct) }, ct);

    private async Task<IActionResult> LiveAsync(Guid id, Func<Task<object>> read, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.M365View, ct) is { } denied) return denied;
        if (demo.Enabled) return Answer(false, DemoMode.Refused);
        try { return new JsonResult(await read(), Texts.Web); }
        catch (M365Exception e) { return Answer(false, M365Changes.Explain(e)); }
    }

    // ---- Benutzer ----

    /// <param name="users">Kennungen der Benutzer, mit Komma getrennt.</param>
    /// <param name="block">true = sperren und überall abmelden, false = entsperren.</param>
    /// <param name="directory">true = Konten aus dem Active Directory auch dort sperren oder entsperren.</param>
    public Task<IActionResult> OnPostUserBlockAsync(Guid id, string? users, bool block, bool directory, CancellationToken ct) => ManageAsync(id, [Permissions.M365Users], async () =>
        await Changes.BlockAsync(db, Tenant, List(users), block, directory ? await InDirectoryAsync(List(users), block ? AdOps.Disable : AdOps.Enable, new(), null, false, ct) : Nowhere, Me, ct), ct);
    public Task<IActionResult> OnPostUserSignOutAsync(Guid id, string? users, CancellationToken ct) => ManageAsync(id, [Permissions.M365Users], () => Changes.SignOutAsync(db, Tenant, List(users), Me, ct), ct);
    public Task<IActionResult> OnPostUserMfaAsync(Guid id, string? users, CancellationToken ct) => ManageAsync(id, [Permissions.M365Passwords], () => Changes.MfaAsync(db, Tenant, List(users), Me, ct), ct);

    /// <param name="must">Der Benutzer muss es bei der nächsten Anmeldung ändern.</param>
    public Task<IActionResult> OnPostUserPasswordAsync(Guid id, Guid user, string? password, bool must, CancellationToken ct) => ManageAsync(id, [Permissions.M365Passwords], async () =>
    {
        M365Changes.Password(password);
        // Ein Konto aus dem Active Directory hat sein Kennwort dort.
        var ad = (await InDirectoryAsync([user], AdOps.Password, new(MustChange: must, Unlock: true), password, true, ct)).Values.FirstOrDefault();
        return await Changes.PasswordAsync(db, Tenant, user, password!, must, ad, Me, ct);
    }, ct);

    /// <param name="add">Kennungen der Lizenzen, die dazukommen.</param>
    /// <param name="remove">Kennungen der Lizenzen, die wegfallen.</param>
    /// <param name="location">Land für Konten, bei denen noch keins steht, zum Beispiel DE.</param>
    public Task<IActionResult> OnPostUserLicensesAsync(Guid id, string? users, string? add, string? remove, string? location, CancellationToken ct) => ManageAsync(id, [Permissions.M365Licenses], () =>
        Changes.LicensesAsync(db, Tenant, List(users), List(add), List(remove), Land(location), Me, ct), ct);

    private static string Land(string? text) => text?.Trim().ToUpperInvariant() is { Length: > 0 } land ? M365Changes.Country().IsMatch(land) ? land : throw new MicrosoftSetupException("Das Land besteht aus zwei Buchstaben, zum Beispiel DE.") : "DE";

    /// <param name="add">Kennungen der Gruppen, in die sie kommen.</param>
    /// <param name="remove">Kennungen der Gruppen, aus denen sie gehen.</param>
    public Task<IActionResult> OnPostUserGroupsAsync(Guid id, string? users, string? add, string? remove, CancellationToken ct) => ManageAsync(id, [Permissions.M365Licenses], () => Changes.MembersAsync(db, Tenant, List(users), List(add), List(remove), Me, ct), ct);

    /// <summary>Neuer Mitarbeiter: Konto anlegen, Lizenzen und Gruppen zuweisen.</summary>
    public Task<IActionResult> OnPostUserCreateAsync(Guid id, string? name, string? first, string? last, string? upn, string? password, bool must, string? department, string? title, string? location, string? skus, string? groups, CancellationToken ct)
    {
        var (licenses, teams) = (List(skus), List(groups));
        return ManageAsync(id, licenses.Count + teams.Count > 0 ? [Permissions.M365Users, Permissions.M365Licenses] : [Permissions.M365Users], () =>
            Changes.CreateAsync(db, Tenant, new(Text(name, 256), Text(first, 64), Text(last, 64), (upn ?? "").Trim(), password ?? "", must, true, Text(department, 64), Text(title, 128), Land(location), licenses, teams), Me, ct), ct);
    }

    private static string Text(string? text, int most) => Bastion.Server.Customers.Validation.Clean(text ?? "", most).Trim();

    /// <summary>Mitarbeiter geht: sperren, abmelden, Postfach übergeben, Lizenz freigeben.</summary>
    /// <param name="block">Anmeldung sperren.</param>
    /// <param name="signOut">Überall abmelden.</param>
    /// <param name="shared">Postfach in ein freigegebenes umwandeln.</param>
    /// <param name="forward">Neue E-Mails an diese Adresse weiterleiten.</param>
    /// <param name="keep">Beim Weiterleiten eine Kopie im Postfach lassen.</param>
    /// <param name="access">Dieses Konto bekommt Zugriff auf das Postfach.</param>
    /// <param name="reply">Text der Abwesenheit.</param>
    /// <param name="groups">Aus allen Gruppen nehmen.</param>
    /// <param name="licenses">Lizenzen freigeben.</param>
    /// <param name="directory">Das Konto im Active Directory deaktivieren und sein Kennwort durch ein zufälliges ersetzen.</param>
    /// <param name="directoryGroups">Im Active Directory auch aus allen Gruppen nehmen.</param>
    public Task<IActionResult> OnPostUserLeaveAsync(Guid id, Guid user, bool block, bool signOut, bool shared, string? forward, bool keep, Guid? access, string? reply, bool groups, bool licenses, bool directory, bool directoryGroups, CancellationToken ct)
    {
        M365Leave want = new(block, signOut, shared, forward?.Trim(), keep, access, reply?.Trim(), groups, licenses);
        var mail = shared || access is not null || want.Forward is { Length: > 0 } || want.Reply is { Length: > 0 };
        return ManageAsync(id, [Permissions.M365Users, .. groups || licenses ? [Permissions.M365Licenses] : Array.Empty<string>(), .. mail ? [Permissions.M365Mailboxes] : Array.Empty<string>()], async () =>
        {
            var ad = directory || directoryGroups ? (await InDirectoryAsync([user], AdOps.Leave, new(Enabled: directory ? false : null, Scramble: directory, QuitAll: directoryGroups), null, true, ct)).Values.FirstOrDefault() : null;
            return await Changes.LeaveAsync(db, Tenant, user, want, ad, Me, ct);
        }, ct);
    }

    // ---- Postfächer ----

    /// <param name="user">Anmeldename oder Kennung des Benutzers.</param>
    /// <param name="inside">Text für die eigene Firma.</param>
    /// <param name="outside">Text für alle anderen, leer = derselbe.</param>
    /// <param name="audience">Wer außerhalb eine Antwort bekommt.</param>
    /// <param name="from">Ab wann, leer = sofort.</param>
    /// <param name="until">Bis wann.</param>
    public Task<IActionResult> OnPostMailReplyAsync(Guid id, string? user, bool on, string? inside, string? outside, string? audience, DateTimeOffset? from, DateTimeOffset? until, CancellationToken ct) => ManageAsync(id, [Permissions.M365Mailboxes], () =>
        Changes.SetReplyAsync(db, Tenant, Box(user), new(on, inside ?? "", string.IsNullOrWhiteSpace(outside) ? inside ?? "" : outside, audience is "none" or "contactsOnly" ? audience : "all", from, until), Me, ct), ct);

    /// <param name="to">Dorthin gehen neue E-Mails, leer = keine Weiterleitung mehr.</param>
    /// <param name="keep">Eine Kopie bleibt im Postfach.</param>
    public Task<IActionResult> OnPostMailForwardAsync(Guid id, string? user, string? to, bool keep, CancellationToken ct) => ManageAsync(id, [Permissions.M365Mailboxes], () => Changes.SetForwardAsync(db, Tenant, Box(user), string.IsNullOrWhiteSpace(to) ? null : to.Trim(), keep, Me, ct), ct);

    /// <param name="who">Anmeldename dessen, der den Zugriff bekommt oder verliert.</param>
    /// <param name="full">true = öffnen und verwalten dürfen, false = nicht mehr, leer = so lassen.</param>
    /// <param name="send">true = im Namen des Postfachs senden dürfen, false = nicht mehr, leer = so lassen.</param>
    /// <param name="map">Das Postfach erscheint von selbst in seinem Outlook.</param>
    public Task<IActionResult> OnPostMailAccessAsync(Guid id, string? user, string? who, bool? full, bool? send, bool map, CancellationToken ct) => ManageAsync(id, [Permissions.M365Mailboxes], () => Changes.SetAccessAsync(db, Tenant, Box(user), who ?? "", full, send, map, Me, ct), ct);

    /// <param name="shared">true = in ein freigegebenes umwandeln, false = in ein eigenes.</param>
    public Task<IActionResult> OnPostMailTypeAsync(Guid id, string? user, bool shared, CancellationToken ct) => ManageAsync(id, [Permissions.M365Mailboxes], () => Changes.SetTypeAsync(db, Tenant, Box(user), shared, Me, ct), ct);

    private static string Box(string? user) => user?.Trim() is { Length: > 0 and <= 320 } box ? box : throw new MicrosoftSetupException("Wähle zuerst ein Postfach.");

    // ---- Geräte ----

    /// <param name="devices">Kennungen aus Intune, mit Komma getrennt.</param>
    /// <param name="action">sync, lock, retire oder wipe.</param>
    public Task<IActionResult> OnPostDeviceAsync(Guid id, string? devices, string? action, CancellationToken ct) => ManageAsync(id, [Permissions.M365Devices], () => Changes.DeviceAsync(db, Tenant, List(devices), action ?? "", Me, ct), ct);

    // ---- Vorlagen ----

    /// <param name="template">Diese ändern, leer = eine neue.</param>
    public async Task<IActionResult> OnPostTemplateSaveAsync(Guid id, Guid? template, string? name, string? department, string? title, string? domain, string? location, string? skus, string? groups, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.M365Templates, ct) is { } denied) return denied;
        var text = Text(name, 101);
        if (text.Length is 0 or > 100) return Answer(false, text.Length == 0 ? "Bitte einen Namen angeben." : "Der Name darf höchstens 100 Zeichen haben.");
        string land;
        try { land = Land(location); } catch (MicrosoftSetupException e) { return Answer(false, e.Message); }
        var row = template is { } old ? await db.M365Templates.FirstOrDefaultAsync(t => t.Id == old && t.TenantId == id, ct) : new() { Id = Guid.CreateVersion7(), TenantId = id };
        if (row is null) return Answer(false, "Diese Vorlage gibt es nicht mehr.");
        if (await db.M365Templates.AnyAsync(t => t.TenantId == id && t.Id != row.Id && t.Name == text, ct)) return Answer(false, "Diesen Namen gibt es schon.");
        if (template is null && await db.M365Templates.CountAsync(t => t.TenantId == id, ct) >= 100) return Answer(false, "Mehr als 100 Vorlagen gehen hier nicht.");
        (row.Name, row.UpdatedUtc, row.UpdatedBy) = (text, DateTimeOffset.UtcNow, CurrentUser);
        row.DataJson = System.Text.Json.JsonSerializer.Serialize(new M365Template { Skus = [.. List(skus).Take(50)], Groups = [.. List(groups).Take(30)], Department = Text(department, 64), Title = Text(title, 128), Domain = Text(domain, 200), Location = land }, M365Areas.Json);
        if (template is null) db.M365Templates.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("m365.template.save", Tenant, text, ct);
        return Answer(true, "Gespeichert.", new { id = row.Id });
    }

    public async Task<IActionResult> OnPostTemplateDeleteAsync(Guid id, Guid template, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.M365Templates, ct) is { } denied) return denied;
        if (await db.M365Templates.FirstOrDefaultAsync(t => t.Id == template && t.TenantId == id, ct) is not { } row) return Answer(false, "Diese Vorlage gibt es nicht mehr.");
        db.M365Templates.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("m365.template.delete", Tenant, row.Name, ct);
        return Answer(true, $"„{row.Name}“ gelöscht.");
    }
}
