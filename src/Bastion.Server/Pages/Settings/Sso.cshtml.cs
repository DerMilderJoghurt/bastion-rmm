using Bastion.Server.Data;
using Bastion.Server.SignIn;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Single Sign-on (ab 0.113.0): die Anbieter und ob die Anmeldung mit Kennwort noch offen ist. Ändern geht nur mit Vollzugriff: Wer einen Anbieter einträgt, bestimmt, wem Bastion glaubt.</summary>
[RequirePermission(Permissions.SettingsSsoView, global: true, Change = Permissions.SettingsSso)]
public sealed class SsoModel(BastionDbContext db, ProviderStore store, SignInWays ways, LoginSessions sessions, UserAccess access, AuditLog audit, Demo.DemoMode demo) : PageModel
{
    public const string FullOnly = "Das darf nur jemand mit Vollzugriff ändern: Wer einen Anbieter einträgt, bestimmt, wem Bastion glaubt.";
    public sealed record Row(LoginProviderEntity Provider, ProviderConfig Config, int Links);

    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public SignInWays Ways => ways;
    public bool Full { get; private set; }
    public bool Demo => demo.Enabled;
    /// <summary>Wer das Notfall-Konto sein kann: Vollzugriff und ein Kennwort.</summary>
    public IReadOnlyList<(Guid Id, string Name)> Admins { get; private set; } = [];
    [TempData] public string? Message { get; set; }
    [TempData] public string? Failed { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        Full = (await access.GetAsync(ct)).IsFullAccess;
        var links = await db.LoginLinks.GroupBy(l => l.ProviderId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        Rows = [.. store.All.Select(p => new Row(p, ProviderStore.Read(p), links.GetValueOrDefault(p.Id)))];
        Admins = await AdminsAsync(ct);
    }

    private async Task<IReadOnlyList<(Guid, string)>> AdminsAsync(CancellationToken ct)
    {
        List<(Guid, string)> found = [];
        foreach (var u in await db.Users.AsNoTracking().Where(u => !u.Disabled && u.PasswordHash != "").OrderBy(u => u.Username).ToListAsync(ct))
            if (new EffectiveAccess(await UserAccess.LoadGrantsAsync(db, u.Id, ct)).IsFullAccess) found.Add((u.Id, u.Label == u.Username ? u.Username : $"{u.Label} ({u.Username})"));
        return found;
    }

    private async Task<bool> MayAsync(CancellationToken ct)
    {
        if ((await access.GetAsync(ct)).IsFullAccess) return true;
        Failed = FullOnly;
        return false;
    }

    /// <summary>Solange die Anmeldung mit Kennwort gesperrt ist, muss ein Anbieter übrig bleiben, der schon funktioniert hat.</summary>
    private bool LastWay(Guid id) => ways.Current.Closed && !ways.Proved.Any(p => p.Id != id);
    private const string LastWayText = "Das ist der letzte Anbieter, der nachweislich funktioniert. Öffne zuerst die Anmeldung mit Kennwort wieder.";

    private void EndFor(Guid provider) { foreach (var s in sessions.Open().Where(s => s.External?.Provider == provider)) sessions.End(s, SignOutReasons.Revoked); }

    public async Task<IActionResult> OnPostSwitchAsync(Guid id, bool on, CancellationToken ct)
    {
        if (!await MayAsync(ct)) return RedirectToPage();
        if (await db.LoginProviders.FirstOrDefaultAsync(p => p.Id == id, ct) is not { } row) return RedirectToPage();
        if (!on && LastWay(id)) { Failed = LastWayText; return RedirectToPage(); }
        if (on && ProviderStore.Read(row).Problem(row.Kind) is { } problem) { Failed = problem; return RedirectToPage(); }
        if (row.Enabled != on)
        {
            row.Enabled = on;
            await db.SaveChangesAsync(ct);
            await store.LoadAsync(db, ct);
            if (!on) EndFor(id);
            await audit.WriteAsync("settings.sso", row.Name, on ? "eingeschaltet" : "ausgeschaltet", ct);
        }
        Message = on ? "Der Knopf steht jetzt auf der Anmeldeseite." : "Ausgeschaltet. Wer darüber angemeldet war, ist abgemeldet.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        if (!await MayAsync(ct)) return RedirectToPage();
        if (await db.LoginProviders.FirstOrDefaultAsync(p => p.Id == id, ct) is not { } row) return RedirectToPage();
        if (LastWay(id)) { Failed = LastWayText; return RedirectToPage(); }
        db.LoginProviders.Remove(row);
        await db.SaveChangesAsync(ct);
        await store.LoadAsync(db, ct);
        EndFor(id);
        await audit.WriteAsync("settings.sso.delete", row.Name, ct: ct);
        Message = $"„{row.Name}“ gelöscht. Die Benutzer bleiben. Wer kein Kennwort hat, braucht eins, um sich wieder anzumelden.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostWaysAsync(bool closed, Guid? emergency, CancellationToken ct)
    {
        if (!await MayAsync(ct)) return RedirectToPage();
        if (closed && !ways.Proved.Any()) { Failed = "Melde dich zuerst selbst mit Vollzugriff über einen Anbieter an. So ist sicher, dass du danach noch hineinkommst."; return RedirectToPage(); }
        if (emergency is { } id && (await AdminsAsync(ct)).All(a => a.Item1 != id)) { Failed = "Das Notfall-Konto braucht Vollzugriff und ein Kennwort."; return RedirectToPage(); }
        var (old, next) = (ways.Current, ways.Current with { Closed = closed, Emergency = emergency });
        if (next != old)
        {
            await ways.SaveAsync(db, next, ct);
            var name = emergency is { } e ? await db.Users.Where(u => u.Id == e).Select(u => u.Username).FirstAsync(ct) : "keins";
            await audit.WriteAsync("settings.sso.ways", null, $"{(closed ? "Anmeldung mit Kennwort gesperrt" : "Anmeldung mit Kennwort offen")}, Notfall-Konto: {name}", ct);
        }
        Message = closed ? "Ab jetzt geht es nur noch mit Single Sign-on hinein. Wer schon angemeldet ist, bleibt es." : "Gespeichert. Die Anmeldung mit Kennwort ist offen.";
        return RedirectToPage();
    }
}
