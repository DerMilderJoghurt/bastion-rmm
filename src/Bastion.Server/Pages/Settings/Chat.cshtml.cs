using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Chat;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Einstellungen „Chat“ (ab 0.70.0): globaler Standard und Kunden mit eigener Regel.</summary>
[RequirePermission(Permissions.SettingsChatView, global: true, Change = Permissions.SettingsChat)]
public sealed class ChatModel(BastionDbContext db, ChatRules rules, ChatService chats, LogRetention retention, InterfaceSettings interfaces, AuditLog audit, TimeProvider time) : PageModel
{
    public sealed record CustomerRow(Guid Id, string Name, ChatRule Rule);

    public ChatRule Global => chats.Global;
    /// <summary>Der Benutzer findet den Chat nur, wo das Agent-Fenster an ist.</summary>
    public bool WindowOff => !interfaces.Global.Enabled;
    public IReadOnlyList<CustomerRow> Rows { get; private set; } = [];
    public IReadOnlyList<(Guid Id, string Name)> Available { get; private set; } = [];
    [TempData] public string? Message { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        var customers = await db.Customers.AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct);
        Rows = customers.Where(c => Own(c.Id) is not null).Select(c => new CustomerRow(c.Id, c.Name, Own(c.Id)!)).ToList();
        Available = customers.Where(c => Own(c.Id) is null).Select(c => (c.Id, c.Name)).ToList();
    }

    private ChatRule? Own(Guid customer) => rules.Own(ScopedRules<ChatRule>.Customer, customer);

    public async Task<IActionResult> OnPostAsync(ChatRule rule, CancellationToken ct)
    {
        rule = rule.Clean();
        var before = Global;
        Message = "Globaler Standard gespeichert.";
        if (before == rule) return RedirectToPage();
        await rules.SaveAsync(db, ScopedRules<ChatRule>.GlobalScope, Guid.Empty, rule, ct);
        if (before.Days != rule.Days)
        {
            var days = LogRetention.Areas.ToDictionary(a => a.Key, a => a.Key == LogRetention.Chat ? rule.Days : retention.Days(a.Key));
            await retention.SaveAsync(db, days, ct);
            await retention.PruneAsync(db, time.GetUtcNow(), ct);
            await chats.PruneFilesAsync(db, ct);
        }
        await audit.Compare("Globaler Standard", Describe(before), Describe(rule)).WriteAsync("settings.chat", null, Describe(rule), ct);
        await chats.PushAsync(db, db.Agents, ct);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostScopeAsync(Guid id, bool own, ChatRule rule, CancellationToken ct)
    {
        if (await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) is not { } customer) return NotFound();
        rule = rule.Clean();
        var before = rules.Own(ScopedRules<ChatRule>.Customer, id) is { } was ? Describe(was) : "erbt";
        if (await rules.SaveAsync(db, ScopedRules<ChatRule>.Customer, id, own ? rule : null, ct))
        {
            await audit.Compare("Chat", before, own ? Describe(rule) : "erbt").WriteAsync("customer.chat", customer, own ? $"eigene Regel: {Describe(rule)}" : "erbt", ct);
            await retention.PruneAsync(db, time.GetUtcNow(), ct);
            await chats.PruneFilesAsync(db, ct);
            await chats.PushAsync(db, db.Agents.Where(a => a.Site!.CustomerId == id), ct);
        }
        Message = own ? $"Chat für „{customer.Name}“ gespeichert." : $"„{customer.Name}“ erbt jetzt den globalen Standard.";
        return RedirectToPage();
    }

    /// <summary>Wie viele Nachrichten eine kürzere Frist löschen würde.</summary>
    public async Task<IActionResult> OnGetPreviewAsync(Guid? customer, int days, CancellationToken ct)
    {
        if (!ChatRule.Area.Allows(days)) return BadRequest();
        if (days == 0) return new JsonResult(new { count = 0 });
        var limit = time.GetUtcNow().AddDays(-days);
        var old = customer is { } id ? db.ChatMessages.Where(m => m.Chat!.Agent!.Site!.CustomerId == id) : ChatService.Inheriting(db);
        return new JsonResult(new { count = await old.CountAsync(m => m.AtUtc < limit, ct) });
    }

    internal static string Describe(ChatRule r)
        => !r.Enabled ? "aus" : $"ein, Benutzer schreiben selbst: {Yes(r.SelfWrite)}, Terminalserver: {Yes(r.Terminals)}, Name des Technikers: {Yes(r.ShowName)}, Firma: {(r.Provider.Length > 0 ? r.Provider : "Support")}, Aufbewahrung: {LogRetention.Text(r.Days)}, automatische Antwort: {(r.Reply.Length > 0 ? $"ein ({ChatRule.ReplyText(r.ReplyMinutes)})" : "aus")}, Rückmeldung bei „Erledigt“: {Yes(r.DoneNotice)}, Dateien von Benutzern: {Yes(r.UserFiles)}, höchstens {r.FileMb} MB";
    private static string Yes(bool b) => b ? "ja" : "nein";
}
