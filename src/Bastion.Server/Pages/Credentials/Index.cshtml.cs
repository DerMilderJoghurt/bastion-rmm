using Bastion.Server.Agents;
using Bastion.Server.Credentials;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Pages.Audit;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using static Bastion.Server.Pages.Patching.IndexModel;

namespace Bastion.Server.Pages.Credentials;

/// <summary>
/// Gespeicherte Zugänge für SSH und RDP (ab 0.113.0): Übersicht über alle Kunden, dazu die Abrufe für die Reiter an Kunde, Standort und Gerät
/// und für die Auswahl beim Verbinden. Gezeichnet wird in credentials.js. Kennwörter und Schlüssel gibt keiner der Abrufe heraus.
/// </summary>
[RequirePermission(Permissions.DevicesView)]
public sealed class IndexModel(BastionDbContext db, UserAccess userAccess, CredentialBook book, CredentialSecrets secrets, CredentialOpener opener, SshTerminals ssh, RemoteSessionStore sessions,
    Microsoft.AspNetCore.SignalR.IHubContext<AgentHub, IAgentHubClient> hub, AgentConnectionTracker tracker, AuditLog audit, TimeProvider time) : PageModel
{
    public async Task<IActionResult> OnGetAsync(CancellationToken ct) => (await userAccess.GetAsync(ct)).HasAny(Permissions.CredentialsView) ? Page() : Forbid();

    private string By => User.FindFirst("bastion:display")?.Value ?? User.Identity?.Name ?? "";
    private DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), TimeZoneInfo.Local).DateTime);
    private static JsonResult Answer(bool ok, string message, Guid? id = null) => new(new { ok, message = Texts.Say(message), id });
    private static JsonResult Refused(string right) => new(new { ok = false, message = Texts.Say($"Dafür fehlt das Recht „{Permissions.LabelOf(right)}“.") }) { StatusCode = StatusCodes.Status403Forbidden };

    // ---- Ansehen ----

    /// <summary>Ohne Angabe alle Zugänge, sonst die am Kunden, Standort oder Gerät, geerbte eingeschlossen.</summary>
    /// <param name="scope">customer, site oder device.</param>
    /// <param name="place">Kennung des Kunden, Standorts oder Geräts.</param>
    public async Task<IActionResult> OnGetListAsync(string? scope, Guid? place, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        List<(CredentialEntity C, string? HiddenAt)> found;
        PlaceInfo? here = null;
        if (place is { } id)
        {
            if ((here = await PlaceAsync(scope, id, ct)) is null || !access.Has(Permissions.CredentialsView, here.Customer)) return NotFound();
            if (here.Agent is { } agent) found = [.. (await book.ForDeviceAsync(agent, ct)).Select(f => (f.Credential, f.HiddenAt))];
            else
            {
                var site = here.Site;
                var rows = await db.Credentials.AsNoTracking().Where(c => site != null && c.SiteId == site || c.CustomerId == here.Customer && here.Customer != null).ToListAsync(ct);
                var ids = rows.ConvertAll(c => c.Id);
                var hides = await db.CredentialHides.AsNoTracking().Where(h => ids.Contains(h.CredentialId) && h.SiteId == site && site != null).ToListAsync(ct);
                found = [.. rows.Select(c => (c, CredentialBook.HiddenAt(c, hides)))];
            }
        }
        else if (!access.HasAny(Permissions.CredentialsView)) return Forbid();
        else found = [.. (await db.Credentials.AsNoTracking().ToListAsync(ct)).Select(c => (c, (string?)null))];

        var names = await NamesAsync(found.ConvertAll(f => f.C), ct);
        found.RemoveAll(f => !access.Has(Permissions.CredentialsView, names[f.C.Id].Customer));
        var devices = await book.DevicesAsync(found.ConvertAll(f => f.C), ct);
        var users = await db.Users.AsNoTracking().Select(u => new { u.Id, Name = u.DisplayName ?? u.Username }).ToDictionaryAsync(u => u.Id, u => u.Name, ct);
        var (today, uid) = (Today, userAccess.UserId);
        return new JsonResult(new
        {
            ok = true, add = here is null ? access.HasAny(Permissions.CredentialsEdit) : access.Has(Permissions.CredentialsEdit, here.Customer), use = here is null ? access.HasAny(Permissions.CredentialsUse) : access.Has(Permissions.CredentialsUse, here.Customer),
            ips = here?.Agent is { } a ? CredentialRules.Addresses(a.NetworkJson) : [], domain = here?.Agent is { } b && CredentialRules.InDomain(b) ? new Raw(b.Domain!) : null, name = here is null ? null : new Raw(here.Name),
            online = here?.Agent is { } o && tracker.IsConnected(o.Id),
            rows = found.OrderBy(f => names[f.C.Id].CustomerName, StringComparer.OrdinalIgnoreCase).ThenBy(f => CredentialRules.Title(f.C), StringComparer.OrdinalIgnoreCase).Select(f =>
            {
                var (c, n) = (f.C, names[f.C.Id]);
                return new
                {
                    c.Id, c.Kind, name = new Raw(c.Name), host = c.Host, c.Port, user = new Raw(c.User), domain = new Raw(c.Domain), hasPassword = c.HasPassword, hasKey = c.HasKey, note = new Raw(c.Note), c.Applies, c.Confirm,
                    users = c.UserIds.Select(u => new { id = u, name = new Raw(users.GetValueOrDefault(u) ?? "–") }), title = new Raw(CredentialRules.Title(c)),
                    from = CredentialRules.ScopeOf(c), source = new Raw(n.Name), placeId = c.CustomerId ?? c.SiteId ?? c.AgentId, customer = new Raw(n.CustomerName), customerId = n.Customer,
                    inherited = here is not null && CredentialRules.ScopeOf(c) != here.Scope, hiddenAt = f.HiddenAt, devices = devices.GetValueOrDefault(c.Id),
                    expires = c.ExpiresOn?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), remind = c.RemindDays, days = CredentialRules.DaysLeft(c, today), changed = c.SecretUtc?.ToUnixTimeMilliseconds(),
                    used = c.LastUsedUtc?.ToUnixTimeMilliseconds(), usedBy = new Raw(c.LastUsedBy), usedOn = new Raw(c.LastUsedOn), updated = c.UpdatedUtc.ToUnixTimeMilliseconds(), updatedBy = new Raw(c.UpdatedBy),
                    edit = access.Has(Permissions.CredentialsEdit, n.Customer), delete = access.Has(Permissions.CredentialsDelete, n.Customer), use = access.Has(Permissions.CredentialsUse, n.Customer) && CredentialBook.AllowedFor(c, uid),
                };
            }),
        });
    }

    /// <summary>Zugänge zur Auswahl beim Verbinden, der zuletzt benutzte oben.</summary>
    /// <param name="device">Gerät, zu dem es gehen soll.</param>
    /// <param name="kind">ssh oder rdp.</param>
    public async Task<IActionResult> OnGetChoicesAsync(Guid device, string kind, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await PlaceAsync(CredentialRules.Device, device, ct) is not { Agent: { } agent } here || !access.Has(Permissions.DevicesView, here.Customer)) return NotFound();
        var uid = userAccess.UserId;
        if (!access.Has(Permissions.CredentialsUse, here.Customer)) return new JsonResult(new { ok = true, list = Array.Empty<object>(), add = false });
        var used = await db.CredentialUses.AsNoTracking().Where(u => u.AgentId == device && u.UserId == uid).ToDictionaryAsync(u => u.CredentialId, u => u.Utc, ct);
        var own = CredentialRules.Addresses(agent.NetworkJson);
        var me = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid, ct);
        var (network, today) = (access.Has(Permissions.VpnNetworkTunnel, here.Customer), Today);
        return new JsonResult(new
        {
            ok = true, add = access.Has(Permissions.CredentialsEdit, here.Customer),
            list = (await book.ForDeviceAsync(agent, ct)).Where(f => f.HiddenAt is null && f.Credential.Kind == kind && CredentialBook.AllowedFor(f.Credential, uid)).OrderByDescending(f => used.GetValueOrDefault(f.Credential.Id)).Select(f =>
            {
                var (c, host) = (f.Credential, CredentialRules.Behind(f.Credential, own));
                return new
                {
                    c.Id, title = new Raw(c.Name.Length > 0 ? c.Name : CredentialRules.Account(c)), account = new Raw(CredentialRules.Account(c)), address = c.Host ?? (own.Count > 0 ? own[0] : ""), c.Port, other = host is not null, f.From, source = new Raw(f.Source),
                    note = new Raw(c.Note), secret = c.HasPassword || c.HasKey, ask = c.Confirm && me is not null ? CredentialConfirm.WayOf(me) : null, days = CredentialRules.DaysLeft(c, today), used = used.TryGetValue(c.Id, out var at) ? at.ToUnixTimeMilliseconds() : (long?)null,
                    locked = host is not null && !network ? Texts.Say($"Dafür fehlt das Recht „{Permissions.LabelOf(Permissions.VpnNetworkTunnel)}“.") : null,
                };
            }),
        });
    }

    /// <summary>Geräte, an denen ein Zugang angeboten wird.</summary>
    /// <param name="credential">Zugang.</param>
    public async Task<IActionResult> OnGetDevicesAsync(Guid credential, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await db.Credentials.AsNoTracking().FirstOrDefaultAsync(c => c.Id == credential, ct) is not { } c || !access.Has(Permissions.CredentialsView, await book.CustomerOfAsync(c, ct))) return NotFound();
        var ids = (await book.CoveredAsync([c], ct))[c.Id];
        var list = await db.Agents.AsNoTracking().Where(a => ids.Contains(a.Id)).Select(a => new { a.Id, a.Hostname, Site = a.Site != null ? a.Site.Name : "" }).ToListAsync(ct);
        return new JsonResult(new { ok = true, devices = list.OrderBy(a => a.Hostname, StringComparer.OrdinalIgnoreCase).Select(a => new { a.Id, name = new Raw(a.Hostname), site = new Raw(a.Site), online = tracker.IsConnected(a.Id) }) });
    }

    /// <summary>Kunden, Standorte und Benutzer für das Fenster zum Anlegen.</summary>
    public async Task<IActionResult> OnGetPlacesAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.CredentialsEdit)) return Forbid();
        var customers = (await db.Customers.AsNoTracking().Select(c => new { c.Id, c.Name, Sites = c.Sites.Select(s => new { s.Id, s.Name }).ToList() }).ToListAsync(ct)).Where(c => access.Has(Permissions.CredentialsEdit, c.Id)).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase);
        return new JsonResult(new
        {
            ok = true, customers = customers.Select(c => new { c.Id, name = new Raw(c.Name), sites = c.Sites.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Select(s => new { s.Id, name = new Raw(s.Name) }) }),
            users = (await db.Users.AsNoTracking().Where(u => !u.Disabled).Select(u => new { u.Id, Name = u.DisplayName ?? u.Username }).ToListAsync(ct)).OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase).Select(u => new { u.Id, name = new Raw(u.Name) }),
        });
    }

    // ---- Ändern ----

    /// <summary>Leere Angaben lassen beim Ändern alles, wie es ist. Kennwort und Schlüssel lassen sich nur ersetzen, nie lesen.</summary>
    /// <param name="credential">Leer = neu anlegen.</param>
    /// <param name="scope">Wo der Zugang steht: customer, site oder device.</param>
    /// <param name="place">Kennung des Kunden, Standorts oder Geräts.</param>
    /// <param name="kind">ssh oder rdp.</param>
    /// <param name="name">Servername oder ein eigener Name, freiwillig.</param>
    /// <param name="host">Festes Ziel als IPv4-Adresse. „auto“ = das Gerät, mit dem man sich verbindet.</param>
    /// <param name="port">Ohne Angabe 22 oder 3389.</param>
    /// <param name="user">Benutzer auf dem Zielgerät.</param>
    /// <param name="domain">Domäne, nur bei RDP. „-“ leert das Feld.</param>
    /// <param name="password">Neues Kennwort.</param>
    /// <param name="key">Neuer privater SSH-Schlüssel.</param>
    /// <param name="passphrase">Kennwort des Schlüssels.</param>
    /// <param name="clear">password oder key: Das löschen.</param>
    /// <param name="note">Notiz.</param>
    /// <param name="applies">Welche Geräte ihn erben: all, domain oder local.</param>
    /// <param name="users">Kennungen der Benutzer, die ihn benutzen dürfen, mit Komma. „all“ = alle mit dem Recht.</param>
    /// <param name="confirm">Vor jedem Verbinden bestätigen lassen.</param>
    /// <param name="expires">Ablaufdatum als JJJJ-MM-TT. „-“ = läuft nicht ab.</param>
    /// <param name="remind">So viele Tage vorher erinnern.</param>
    public async Task<IActionResult> OnPostSaveAsync(Guid? credential, string? scope, Guid? place, string? kind, string? name, string? host, int? port, string? user, string? domain, string? password, string? key, string? passphrase,
        string? clear, string? note, string? applies, string? users, bool? confirm, string? expires, short? remind, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var now = time.GetUtcNow();
        CredentialEntity c;
        PlaceInfo? here;
        if (credential is { } id)
        {
            if (await db.Credentials.FirstOrDefaultAsync(x => x.Id == id, ct) is not { } old) return Answer(false, "Diesen Zugang gibt es nicht mehr.");
            (c, here) = (old, await PlaceAsync(CredentialRules.ScopeOf(old), old.CustomerId ?? old.SiteId ?? old.AgentId!.Value, ct));
        }
        else
        {
            if (place is not { } at || (here = await PlaceAsync(scope, at, ct)) is null) return Answer(false, "Bitte einen Kunden, einen Standort oder ein Gerät wählen.");
            c = new() { Id = Guid.CreateVersion7(), CreatedUtc = now, CreatedBy = By };
            _ = here.Scope switch { CredentialRules.Customer => c.CustomerId = at, CredentialRules.Site => c.SiteId = at, _ => c.AgentId = at };
        }
        if (here is null || !access.Has(Permissions.CredentialsEdit, here.Customer)) return Refused(Permissions.CredentialsEdit);
        var before = credential is null ? "" : CredentialRules.Title(c);

        if (kind is not null && kind != c.Kind || credential is null)
        {
            c.Kind = kind ?? ConnectModes.Rdp;
            if (port is null) c.Port = ConnectModes.DefaultPort(c.Kind);
        }
        if (name is not null) c.Name = Bastion.Server.Customers.Validation.Clean(name, 100).Trim();
        if (host is not null) c.Host = host.Trim() is var h && h is "" or "auto" ? null : h.Length > 45 ? h[..45] : h;
        if (port is { } p) c.Port = p;
        if (user is not null) c.User = user.Trim();
        if (domain is not null) c.Domain = domain.Trim() is "-" ? "" : domain.Trim();
        if (c.Kind == ConnectModes.Ssh) c.Domain = "";
        // „FIRMA\meier“ im Feld Benutzer meint dasselbe.
        else if (c.Domain.Length == 0 && c.User.Split('\\') is [{ Length: > 0 } left, { Length: > 0 } right]) (c.Domain, c.User) = (left == "." ? "" : left, right);
        if (note is not null) c.Note = Bastion.Server.Customers.Validation.Clean(note, 1000).Trim();
        if (applies is not null) c.Applies = applies;
        if (c.AgentId is not null) c.Applies = CredentialRules.All;
        if (confirm is { } sure) c.Confirm = sure;
        if (remind is { } days) c.RemindDays = days;
        if (expires is not null)
        {
            if (expires is "-" or "") c.ExpiresOn = null;
            else if (DateOnly.TryParseExact(expires, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var end)) c.ExpiresOn = end;
            else return Answer(false, "Das Ablaufdatum ist ungültig.");
        }
        if (users is not null)
        {
            var wanted = users.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(u => u != "all").Select(u => Guid.TryParse(u, out var g) ? g : (Guid?)null).ToList();
            var ids = wanted.OfType<Guid>().Distinct().ToList();
            if (wanted.Contains(null) || await db.Users.CountAsync(u => ids.Contains(u.Id), ct) != ids.Count) return Answer(false, "Einen der gewählten Benutzer gibt es nicht mehr.");
            c.UserIds = ids;
        }
        if (CredentialRules.Problem(c) is { } problem) return Answer(false, problem);

        // Ein nicht mehr lesbares Geheimnis lässt sich nur ersetzen, nicht ergänzen.
        var secret = secrets.Read(c) ?? new();
        var next = secret;
        if (!string.IsNullOrEmpty(password)) next = next with { Password = password.Length > 512 ? null : password };
        else if (clear == "password") next = next with { Password = null };
        if (password is { Length: > 512 }) return Answer(false, "Das Kennwort ist zu lang.");
        if (!string.IsNullOrWhiteSpace(key))
        {
            if (key.Length > 20_000) return Answer(false, "Der Schlüssel ist zu lang.");
            try { using var _ = SshLogin.ReadKey(key, passphrase); }
            catch (TunnelException ex) { return Answer(false, ex.Message); }
            next = next with { Key = key.Trim(), Passphrase = string.IsNullOrEmpty(passphrase) ? null : passphrase };
        }
        else if (clear == "key" || c.Kind == ConnectModes.Rdp) next = next with { Key = null, Passphrase = null };
        if (next != secret) { secrets.Write(c, next); c.SecretUtc = now; }

        (c.UpdatedUtc, c.UpdatedBy) = (now, By);
        if (credential is null) db.Credentials.Add(c);
        await db.SaveChangesAsync(ct);
        var title = CredentialRules.Title(c);
        await audit.WriteAsync("credential.save", here.Audit, string.Join(", ", new[]
        {
            $"{ConnectModes.Label(c.Kind)} „{title}“", credential is null ? "neu" : before != title ? $"bisher „{before}“" : null, next.Password != secret.Password ? next.Password is null ? "Kennwort gelöscht" : credential is null ? null : "neues Kennwort" : null,
            next.Key != secret.Key ? next.Key is null ? "Schlüssel gelöscht" : "neuer Schlüssel" : null,
        }.OfType<string>()), ct);
        return Answer(true, "Zugang gespeichert.", c.Id);
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid credential, CancellationToken ct)
    {
        if (await db.Credentials.FirstOrDefaultAsync(x => x.Id == credential, ct) is not { } c) return Answer(false, "Diesen Zugang gibt es nicht mehr.");
        var here = await PlaceAsync(CredentialRules.ScopeOf(c), c.CustomerId ?? c.SiteId ?? c.AgentId!.Value, ct);
        if (here is null || !(await userAccess.GetAsync(ct)).Has(Permissions.CredentialsDelete, here.Customer)) return Refused(Permissions.CredentialsDelete);
        db.Credentials.Remove(c);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("credential.delete", here.Audit, $"{ConnectModes.Label(c.Kind)} „{CredentialRules.Title(c)}“", ct);
        return Answer(true, "Zugang gelöscht.");
    }

    /// <summary>Blendet einen geerbten Zugang an einem Standort oder Gerät aus oder wieder ein.</summary>
    /// <param name="credential">Zugang, der weiter oben steht.</param>
    /// <param name="scope">site oder device.</param>
    /// <param name="place">Kennung des Standorts oder Geräts.</param>
    /// <param name="hide">false = wieder einblenden.</param>
    public async Task<IActionResult> OnPostHideAsync(Guid credential, string scope, Guid place, bool hide, CancellationToken ct)
    {
        if (await PlaceAsync(scope, place, ct) is not { } here || here.Scope == CredentialRules.Customer) return Answer(false, "Bitte einen Standort oder ein Gerät wählen.");
        if (!(await userAccess.GetAsync(ct)).Has(Permissions.CredentialsEdit, here.Customer)) return Refused(Permissions.CredentialsEdit);
        if (await db.Credentials.AsNoTracking().FirstOrDefaultAsync(x => x.Id == credential, ct) is not { } c || !(c.CustomerId is { } customer && customer == here.Customer || here.Agent is { } a && c.SiteId is { } s && s == a.SiteId)) return Answer(false, "Diesen Zugang gibt es hier nicht.");
        var (site, agent) = here.Agent is null ? (here.Site, (Guid?)null) : (null, here.Agent.Id);
        var rows = await db.CredentialHides.Where(h => h.CredentialId == credential && h.SiteId == site && h.AgentId == agent).ToListAsync(ct);
        if (hide == rows.Count > 0) return Answer(true, hide ? "Zugang ausgeblendet." : "Zugang eingeblendet.");
        if (hide) db.CredentialHides.Add(new() { Id = Guid.CreateVersion7(), CredentialId = credential, SiteId = site, AgentId = agent }); else db.CredentialHides.RemoveRange(rows);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(hide ? "credential.hide" : "credential.show", here.Audit, $"{ConnectModes.Label(c.Kind)} „{CredentialRules.Title(c)}“", ct);
        return Answer(true, hide ? "Zugang ausgeblendet." : "Zugang eingeblendet.");
    }

    /// <summary>Ein einziger Anmeldeversuch, damit kein Konto gesperrt wird.</summary>
    /// <param name="credential">Zugang.</param>
    /// <param name="device">Gerät, über das getestet wird.</param>
    /// <param name="given">Code oder Kennwort, wenn der Zugang eine Bestätigung verlangt.</param>
    public async Task<IActionResult> OnPostTestAsync(Guid credential, Guid device, string? given, CancellationToken ct)
    {
        if (await PlaceAsync(CredentialRules.Device, device, ct) is not { Agent: { } agent } here || !(await userAccess.GetAsync(ct)).Has(Permissions.DevicesView, here.Customer)) return Answer(false, "Dieses Gerät gibt es nicht mehr.");
        if (await db.Credentials.AsNoTracking().Where(c => c.Id == credential).Select(c => c.Kind).FirstOrDefaultAsync(ct) is not { } kind) return Answer(false, "Diesen Zugang gibt es nicht mehr.");
        var (ready, problem, ask) = await opener.OpenAsync(agent, credential, kind, given, HttpContext, ct);
        if (ready is null) return new JsonResult(new { ok = false, message = Texts.Say(problem), ask });
        if (!ready.Credential.HasPassword && !ready.Credential.HasKey) return Answer(false, "In diesem Zugang ist kein Kennwort gespeichert, es gibt nichts zu testen.");
        var user = User.Identity?.Name ?? "unbekannt";
        var c = ready.Credential;
        string? wrong;
        if (kind == ConnectModes.Ssh) wrong = await ssh.TestAsync(new(agent, ready.Host, c.Port, ready.Shown, c.User, ready.Secrets, ready.Scope), user, ct);
        else
            try
            {
                await using var tunnel = await NetTunnel.OpenAsync(sessions, hub, agent, user, ConnectModes.Rdp, c.Port, ready.Host, ready.Scope, ct);
                wrong = await RdpCheck.TryAsync(tunnel.Port, c.User, c.Domain, ready.Secrets.Password!, ct);
            }
            catch (TunnelException ex) { wrong = ex.Message; }
        await audit.WriteAsync("credential.test", agent, ready.Details, ct, wrong);
        return Answer(wrong is null, wrong ?? $"Die Anmeldung an {ready.Shown} hat geklappt.");
    }

    // ---- Wo ----

    private sealed record PlaceInfo(string Scope, string Name, Guid? Customer, Guid? Site, AgentEntity? Agent, AuditTarget Audit);

    private async Task<PlaceInfo?> PlaceAsync(string? scope, Guid id, CancellationToken ct) => scope switch
    {
        CredentialRules.Customer when await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) is { } c => new(scope, c.Name, c.Id, null, null, c),
        CredentialRules.Site when await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) is { } s => new(scope, s.Name, s.CustomerId, s.Id, null, s),
        CredentialRules.Device when await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id, ct) is { } a => new(scope, a.Hostname, a.Site?.CustomerId, a.SiteId, a, a),
        _ => null,
    };

    private sealed record Origin(string Name, Guid? Customer, string CustomerName);

    private async Task<Dictionary<Guid, Origin>> NamesAsync(List<CredentialEntity> list, CancellationToken ct)
    {
        var (sites, agents) = (list.Select(c => c.SiteId).OfType<Guid>().ToHashSet(), list.Select(c => c.AgentId).OfType<Guid>().ToHashSet());
        var customers = await db.Customers.AsNoTracking().Select(c => new { c.Id, c.Name }).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var bySite = await db.Sites.AsNoTracking().Where(s => sites.Contains(s.Id)).Select(s => new { s.Id, s.Name, s.CustomerId }).ToDictionaryAsync(s => s.Id, ct);
        var byAgent = await db.Agents.AsNoTracking().Where(a => agents.Contains(a.Id)).Select(a => new { a.Id, a.Hostname, Customer = a.Site != null ? (Guid?)a.Site.CustomerId : null }).ToDictionaryAsync(a => a.Id, ct);
        string Name(Guid? id) => id is { } x ? customers.GetValueOrDefault(x) ?? "" : "";
        return list.ToDictionary(c => c.Id, c => c.CustomerId is { } own ? new Origin(Name(own), own, Name(own))
            : c.SiteId is { } s ? bySite.TryGetValue(s, out var site) ? new(site.Name, site.CustomerId, Name(site.CustomerId)) : new("", null, "")
            : byAgent.TryGetValue(c.AgentId!.Value, out var agent) ? new(agent.Hostname, agent.Customer, Name(agent.Customer)) : new("", null, ""));
    }
}
