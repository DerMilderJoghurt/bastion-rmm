using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Users;

/// <summary>Schreibt ins Protokoll (Activity Feed). Wer und von wo kommt aus der aktuellen Anfrage. Kennwörter gehören nie hinein.</summary>
public sealed class AuditLog(BastionDbContext db, IHttpContextAccessor http, TimeProvider time, ILogger<AuditLog> logger, AuditChain? chain = null)
{
    /// <summary>Akteur für alles, was ein Agent von sich aus meldet, und für Aufgaben des Servers.</summary>
    public const string AgentActor = "Agent", SystemActor = "System";

    /// <param name="error">Fehlertext; gesetzt = Aktion fehlgeschlagen.</param>
    /// <param name="jobId">Auftrag läuft auf dem Gerät weiter; das Ergebnis trägt <see cref="CompleteJobAsync"/> nach.</param>
    public Task WriteAsync(string action, AuditTarget? target = null, string details = "", CancellationToken ct = default, string? error = null, string? jobId = null)
        => WriteAsAsync(UserAccess.GetUserId(http.HttpContext?.User), http.HttpContext?.User.Identity?.Name ?? "", action, target, details, ct, error, jobId);

    /// <summary>Wer gerade handelt, ohne Anfrage der Server selbst.</summary>
    public string Actor => http.HttpContext?.User.Identity?.Name is { Length: > 0 } name ? name : SystemActor;

    /// <summary>Id dazu, null = der Server selbst.</summary>
    public Guid? UserId => UserAccess.GetUserId(http.HttpContext?.User);

    private readonly List<AuditChange> _next = [];

    /// <summary>Alter und neuer Wert für den nächsten Eintrag. Nur nötig, wo <see cref="AuditChanges"/> es nicht von selbst sieht, etwa bei Einstellungen.</summary>
    public AuditLog Compare(string name, string? before, string? after)
    {
        _next.Add(new(name, before, after));
        return this;
    }

    public async Task WriteAsAsync(Guid? userId, string userName, string action, AuditTarget? target = null, string details = "", CancellationToken ct = default,
        string? error = null, string? jobId = null, string? ip = null)
    {
        target ??= "";
        var changes = _next.Concat(db.Changed.Where(Belongs).Select(c => c.Change)).ToList();
        _next.Clear();
        db.Changed.RemoveAll(Belongs);
        var entry = new AuditEntity
        {
            TimeUtc = time.GetUtcNow(),
            UserId = userId,
            UserName = Clip(userName, 64),
            Action = Clip(action, 64),
            Target = Clip(target.Name, 300),
            TargetType = target.Type.Length > 0 ? target.Type : AuditActions.TypeOf(action),
            TargetId = target.Id,
            AgentId = target.AgentId,
            Details = Clip(details, 2000),
            Success = error is not null ? false : jobId is not null ? null : true,
            Error = Clip(error ?? "", 1000),
            JobId = jobId is null ? null : Clip(jobId, 64),
            ChangesJson = AuditChanges.ToJson(changes),
            Ip = Clip(ip ?? http.HttpContext?.Connection.RemoteIpAddress?.ToString() ?? "", 64),
        };
        try
        {
            // Ohne das Abbruchsignal der Anfrage: Wer den Tab gleich nach dem Klick schließt, hat die Aktion trotzdem ausgelöst.
            (entry.CustomerId, entry.CustomerName) = await CustomerOfAsync(target);
            // Aufrufer schreiben ins Protokoll, nachdem ihre eigenen Änderungen gespeichert sind.
            db.AuditLog.Add(entry);
            await db.SaveChangesAsync(CancellationToken.None);
            chain?.Wake();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Protokolleintrag {Action} konnte nicht gespeichert werden", OneLine(action));
        }
        finally
        {
            db.Entry(entry).State = EntityState.Detached;
        }
        logger.LogInformation("Protokoll: {User} {Action} {Target} {Details} {Error}", OneLine(userName), OneLine(action), OneLine(target.Name), OneLine(details), OneLine(error));

        bool Belongs((Guid? Owner, AuditChange) c) => c.Owner is { } owner && (owner == target.Id || owner == target.AgentId);
    }

    private readonly Dictionary<Guid, string> _customerNames = [];

    /// <summary>Kunde zum Ziel. Der Name steht mit im Eintrag, damit er auch nach dem Löschen lesbar bleibt.</summary>
    private async Task<(Guid? Id, string Name)> CustomerOfAsync(AuditTarget target)
    {
        var id = target.CustomerId;
        if (id is null && target.SiteId is { } site)
            id = await db.Sites.Where(s => s.Id == site).Select(s => (Guid?)s.CustomerId).FirstOrDefaultAsync();
        else if (id is null && target.AgentId is { } agent)
            id = await db.Agents.Where(a => a.Id == agent && a.Site != null).Select(a => (Guid?)a.Site!.CustomerId).FirstOrDefaultAsync();
        if (id is not { } customer) return (null, "");
        if (target.Type == "customer") return (customer, Clip(target.Name, 200));
        if (!_customerNames.TryGetValue(customer, out var name))
            _customerNames[customer] = name = await db.Customers.Where(c => c.Id == customer).Select(c => c.Name).FirstOrDefaultAsync() ?? "";
        return (customer, name);
    }

    /// <summary>Trägt das Ergebnis eines Auftrags nach, den das Gerät im Hintergrund ausgeführt hat (Installationen, Updates).</summary>
    public async Task<bool> CompleteJobAsync(Guid agentId, string jobId, bool ok, string message)
    {
        var error = ok ? "" : Clip(string.IsNullOrWhiteSpace(message) ? AuditResults.UnknownError : message.Trim(), 1000);
        // Bei „Tools aktualisieren“ steht erst am Ende fest, was daraus geworden ist.
        var summary = ok ? Clip(message.Trim(), 1000) : "";
        return await db.AuditLog.Where(a => a.AgentId == agentId && a.JobId == jobId && a.Success == null)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Details, a => a.Action == "background.tools" && summary != "" ? a.Details + ": " + summary : a.Details).SetProperty(a => a.FinishedUtc, time.GetUtcNow()).SetProperty(a => a.Success, ok).SetProperty(a => a.Error, error)) > 0;
    }

    /// <summary>Ein Zeilenumbruch in einer Eingabe soll im Container-Log nicht wie ein eigener Eintrag aussehen.</summary>
    internal static string OneLine(string? value) => (value ?? "").Replace('\r', ' ').Replace('\n', ' ');
    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];
}

public static class AuditResults
{
    public const string UnknownError = "Unbekannter Fehler";

    /// <summary>Fehlertext fürs Protokoll, null bei Erfolg.</summary>
    public static string? Failure(this AgentActionResult result)
        => result.Ok ? null : string.IsNullOrWhiteSpace(result.Message) ? UnknownError : result.Message;

    /// <summary>Nummer, unter der der Agent Ursache und Protokoll eines Fehlers nachreicht (ab Agent 0.82.0).</summary>
    public static string? ReportId(this AgentActionResult result)
        => !result.Ok && result.Output?.StartsWith(AgentActions.ReportPrefix, StringComparison.Ordinal) == true ? result.Output[AgentActions.ReportPrefix.Length..] : null;

    /// <summary>Auftrags-Id, wenn der Agent das Ergebnis später nachreicht (ab Agent 0.46.0).</summary>
    public static string? JobId(this AgentActionResult result)
        => result.Ok && result.Output?.StartsWith(AgentActions.JobPrefix, StringComparison.Ordinal) == true ? result.Output[AgentActions.JobPrefix.Length..] : null;
}
