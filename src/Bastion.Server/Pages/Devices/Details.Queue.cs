using Bastion.Server.Data;
using Bastion.Server.Notices;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>Vorgemerkte Aufträge für ein Gerät, das offline ist oder war (ab 0.70.4).</summary>
public sealed partial class DetailsModel
{
    private const int MaxQueueRows = 200;

    /// <summary>Was wartet, gerade läuft oder in den letzten 30 Tagen daraus wurde. Zu sehen ist nur, wofür das Recht reicht.</summary>
    public async Task<IActionResult> OnGetQueueAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesView, track: false, ct);
        if (agent is null) return denied!;
        var access = await userAccess.GetAsync(ct);
        var customer = agent.Site?.CustomerId;
        var rows = (await db.QueuedActions.AsNoTracking().Where(q => q.AgentId == id).OrderByDescending(q => q.CreatedUtc).Take(MaxQueueRows).ToListAsync(ct)).Where(q => access.Has(Permissions.Current(q.Permission), customer))
            .Select(q => new QueueRow(q.Id.ToString(), AuditActions.Describe(q.Action), q.Details, q.UserName, q.CreatedUtc, q.ExpiresUtc, q.State, q.Message, q.FinishedUtc));
        if (access.Has(Permissions.DevicesMessageView, customer))
            rows = rows.Concat((await db.NoticeRecipients.AsNoTracking().Where(r => r.AgentId == id && r.State == NoticeService.Queued).Select(r => new { r.Id, r.Notice!.Title, r.Notice.Author, r.Notice.SentUtc }).ToListAsync(ct))
                .Select(r => new QueueRow($"notice:{r.Id}", AuditActions.Describe("device.message"), r.Title, r.Author, r.SentUtc, r.SentUtc + notices.QueueAge, QueuedActionEntity.Waiting, null, null)));
        return new JsonResult(rows.OrderByDescending(r => r.At).ToList());
    }

    public sealed record QueueRow(string Id, string Action, string Details, string User, DateTimeOffset At, DateTimeOffset Expires, string State, string? Message, DateTimeOffset? Finished);

    public async Task<IActionResult> OnPostQueueCancelAsync(Guid id, string? entry, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesViewUnqueue, track: false, ct);
        if (agent is null) return denied!;
        if (entry?.StartsWith("notice:", StringComparison.Ordinal) == true && long.TryParse(entry[7..], out var recipient))
        {
            if ((await AuthorizeAsync(id, Permissions.DevicesMessageOne, track: false, ct)).Denied is { } no) return no;
            var text = $"Zurückgenommen von {CurrentUser}";
            var taken = await db.NoticeRecipients.Where(r => r.Id == recipient && r.AgentId == id && r.State == NoticeService.Queued)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.State, Bastion.Shared.Contracts.NoticeStates.Failed).SetProperty(r => r.Info, text).SetProperty(r => r.AtUtc, DateTimeOffset.UtcNow), ct);
            if (taken == 0) return new JsonResult(new { ok = false, message = "Die Nachricht ist schon unterwegs." });
            await audit.WriteAsync("queue.cancel", agent, AuditActions.Describe("device.message"), ct);
            return new JsonResult(new { ok = true, message = "Zurückgenommen." });
        }
        if (!Guid.TryParse(entry, out var key) || await db.QueuedActions.AsNoTracking().FirstOrDefaultAsync(q => q.Id == key && q.AgentId == id, ct) is not { } row) return NotFound();
        if ((await AuthorizeAsync(id, Permissions.Current(row.Permission), track: false, ct)).Denied is { } missing) return missing;
        var problem = await queue.CancelAsync(db, audit, row, CurrentUser, ct);
        if (problem is null) await audit.WriteAsync("queue.cancel", agent, $"{AuditActions.Describe(row.Action)}{(row.Details.Length > 0 ? $": {row.Details}" : "")}", ct);
        return new JsonResult(new { ok = problem is null, message = problem ?? "Zurückgenommen." });
    }
}
