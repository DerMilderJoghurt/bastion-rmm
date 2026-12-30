using Bastion.Server.Credentials;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>SSH im Browser mit einem gespeicherten Zugang (ab 0.113.0). POST meldet neu an, das Terminal zeichnet shell.js.</summary>
public sealed class SshModel(BastionDbContext db, RemoteSessionStore sessions, UserAccess userAccess, CredentialOpener opener, CredentialBook book, SshTerminals terminals, AuditLog audit, TimeProvider time) : PageModel
{
    public AgentEntity Device { get; private set; } = new();
    public Guid Credential { get; private set; }
    public Guid? SessionId { get; private set; }
    public string Shown { get; private set; } = "";
    /// <summary>„code“ oder „password“, solange die Bestätigung noch fehlt.</summary>
    public string? Ask { get; private set; }
    public string? Problem { get; private set; }
    public bool CanScreenshot { get; private set; }
    public bool CanRecord { get; private set; }

    private async Task<(AgentEntity? Agent, IActionResult? Denied)> FindAsync(Guid id, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id, ct);
        var access = await userAccess.GetAsync(ct);
        if (agent is null || !access.Has(Permissions.DevicesView, agent.Site?.CustomerId)) return (null, NotFound());
        return access.Has(Permissions.CredentialsUse, agent.Site?.CustomerId) ? (agent, null) : (null, Forbid());
    }

    public async Task<IActionResult> OnGetAsync(Guid id, Guid credential, Guid session, CancellationToken ct)
    {
        var (agent, denied) = await FindAsync(id, ct);
        if (agent is null) return denied!;
        var s = sessions.Find(session);
        if (s is null || s.ViewerClaimed || s.AgentId != id || s.Kind != RemoteSession.SshKind || s.UserId != userAccess.UserId)
            // Neu laden (F5): mit demselben Zugang neu anmelden.
            return Partial("_Reconnect", new Shared.ReconnectView($"SSH · {agent.Hostname}", Url.Page("Ssh", new { id })!, [("credential", credential.ToString())]));
        if ((await db.Credentials.AsNoTracking().FirstOrDefaultAsync(c => c.Id == credential, ct)) is not { } c) return NotFound();
        (Device, Credential, SessionId) = (agent, credential, s.Id);
        Shown = $"{c.User}@{(string.IsNullOrEmpty(s.Option) ? agent.Hostname : s.Option)}";
        var access = await userAccess.GetAsync(ct);
        (CanScreenshot, CanRecord) = (access.Has(Permissions.RemoteScreenshot, agent.Site?.CustomerId), access.Has(Permissions.RemoteRecord, agent.Site?.CustomerId));
        return Page();
    }

    /// <param name="credential">Gespeicherter Zugang.</param>
    /// <param name="given">Code oder Kennwort, wenn der Zugang eine Bestätigung verlangt.</param>
    public async Task<IActionResult> OnPostAsync(Guid id, Guid credential, string? given, CancellationToken ct)
    {
        var (agent, denied) = await FindAsync(id, ct);
        if (agent is null) return denied!;
        var (ready, problem, ask) = await opener.OpenAsync(agent, credential, ConnectModes.Ssh, given, HttpContext, ct);
        if (ask is not null)
        {
            if (problem is not null) await audit.WriteAsync("connect.ssh", agent, "", ct, problem);
            (Device, Credential, Ask, Problem) = (agent, credential, ask, problem);
            return Page();
        }
        if (ready is null)
        {
            await audit.WriteAsync("connect.ssh", agent, "", ct, problem);
            return Shared.OfflineView.Blocked(this, "SSH", agent.Hostname, id, Url.Page("Ssh", new { id })!, problem!, ("credential", credential.ToString()));
        }
        var (user, name) = (userAccess.UserId!.Value, User.Identity?.Name ?? "unbekannt");
        var session = terminals.Start(new(agent, ready.Host, ready.Credential.Port, ready.Shown, ready.Credential.User, ready.Secrets, ready.Scope), user, name);
        await audit.WriteAsync("connect.ssh", agent, $"{ready.Details}, im Browser", ct);
        await book.UsedAsync(ready.Credential, agent, user, name, time.GetUtcNow(), ct);
        return RedirectToPage(new { id, credential, session = session.Id });
    }

    /// <summary>Der Benutzer hat den neuen Schlüssel des Servers verglichen und nimmt ihn an.</summary>
    public async Task<IActionResult> OnPostTrustAsync(Guid id, Guid session, string? known, string? seen, CancellationToken ct)
    {
        var (agent, denied) = await FindAsync(id, ct);
        if (agent is null) return denied!;
        if (sessions.Find(session) is not { Kind: RemoteSession.SshKind } s || s.AgentId != id || s.UserId != userAccess.UserId) return NotFound();
        var host = s.Option ?? "";
        // Nur der Schlüssel, den der Benutzer auch gesehen hat. Ohne neuen Schlüssel merkt sich Bastion den nächsten.
        if (await db.SshHostKeys.Where(k => k.AgentId == id && k.Host == host && k.Fingerprint == known).ToListAsync(ct) is not { Count: > 0 } keys) return NotFound();
        if (seen is { Length: > 0 and <= 200 }) foreach (var k in keys) (k.Fingerprint, k.SeenUtc) = (seen, time.GetUtcNow()); else db.SshHostKeys.RemoveRange(keys);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("connect.hostkey", agent, $"{(host.Length > 0 ? host + ", " : "")}bisher {known}, jetzt {(string.IsNullOrEmpty(seen) ? "unbekannt" : seen)}", ct);
        return new JsonResult(new { ok = true });
    }

    /// <summary>Hält einen Screenshot im Protokoll fest. Das Bild selbst bleibt im Browser.</summary>
    public Task<IActionResult> OnPostScreenshotAsync(Guid id, Guid session, bool file, CancellationToken ct) => ShellCapture.ScreenshotAsync(db, sessions, userAccess, audit, id, session, file, ct);

    /// <summary>Anfang und Ende einer Aufzeichnung.</summary>
    public Task<IActionResult> OnPostRecordAsync(Guid id, Guid session, bool on, CancellationToken ct) => ShellCapture.RecordAsync(db, sessions, userAccess, audit, id, session, on, ct);
}
