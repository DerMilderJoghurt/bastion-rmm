using Bastion.Server.Ai;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>KI-Chat (ab 0.113.0): ob es ihn gibt und welche Anbieter antworten.</summary>
[RequirePermission(Permissions.SettingsAiView, global: true, Change = Permissions.SettingsAi)]
public sealed class AiModel(BastionDbContext db, AiStore store, AiMeter meter, AuditLog audit, Demo.DemoMode demo) : PageModel
{
    public AiStore Store => store;
    public bool Demo => demo.Enabled;
    [TempData] public string? Message { get; set; }
    [TempData] public string? Failed { get; set; }

    /// <param name="Unpriced">Tokens ohne eingetragenen Preis.</param>
    public sealed record UsageRow(string User, string Provider, string Model, int Questions, long Input, long Output, decimal Cost, long Unpriced) { public long Tokens => Input + Output; }
    public IReadOnlyList<UsageRow> Usage { get; private set; } = [];
    /// <summary>Erster Tag des gezeigten Monats und des laufenden.</summary>
    public DateOnly Month { get; private set; }
    public DateOnly Now { get; private set; }
    /// <summary>Modelle in der Cloud, für die kein Preis eingetragen ist.</summary>
    public IReadOnlyList<string> Unpriced { get; private set; } = [];

    public async Task OnGetAsync(string? month, CancellationToken ct)
    {
        Now = new(meter.Today.Year, meter.Today.Month, 1);
        Month = DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var asked) && asked <= Now && asked.Year > 2000 ? asked : Now;
        var (from, to) = (Month, Month.AddMonths(1));
        var rows = await db.AiUsage.AsNoTracking().Where(u => u.Day >= from && u.Day < to).GroupBy(u => new { u.UserId, u.Provider, u.Model })
            .Select(g => new { g.Key, Questions = g.Sum(u => u.Questions), Input = g.Sum(u => u.Input), Output = g.Sum(u => u.Output), Cost = g.Sum(u => u.Cost), Unpriced = g.Sum(u => u.Unpriced) }).ToListAsync(ct);
        var ids = rows.Select(r => r.Key.UserId).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName != "" ? u.DisplayName : u.Username, ct);
        Usage = [.. rows.Select(r => new UsageRow(names.GetValueOrDefault(r.Key.UserId, "–"), r.Key.Provider, r.Key.Model, r.Questions, r.Input, r.Output, r.Cost, r.Unpriced)).OrderByDescending(r => r.Cost).ThenByDescending(r => r.Tokens)];
        Unpriced = [.. store.Active.Select(AiStore.Read).Where(c => !c.Local).SelectMany(c => c.Models.Where(m => !c.Prices.ContainsKey(m)))];
    }

    /// <summary>„Änderungen ohne Rückfrage“. Eigener Weg, damit es ihn nur in der Oberfläche gibt und kein Programm und keine KI sich das selbst erlaubt.</summary>
    public async Task<IActionResult> OnPostDirectAsync(bool on, CancellationToken ct)
    {
        if (store.Current.Direct != on)
        {
            await store.SaveAsync(db, store.Current with { Direct = on }, ct);
            await audit.WriteAsync("settings.ai.direct", null, on ? "eingeschaltet" : "ausgeschaltet", ct);
        }
        Message = on ? "Die KI ändert ab jetzt ohne Rückfrage." : "Jede Änderung braucht ab jetzt wieder eine Freigabe.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostAsync(bool enabled, int daily, int days, int trashDays, int monthlyUser, int monthlyAll, bool web, CancellationToken ct)
    {
        if (enabled && !store.Active.Any()) { Failed = "Richte zuerst einen Anbieter ein und schalte ihn ein."; return RedirectToPage(); }
        var (old, next) = (store.Current, (store.Current with { Enabled = enabled, Daily = daily, Days = days, TrashDays = trashDays, MonthlyUser = monthlyUser, MonthlyAll = monthlyAll, Web = web }).Clean());
        if (next != old)
        {
            await store.SaveAsync(db, next, ct);
            audit.Compare("KI-Chat", old.Enabled ? "ein" : "aus", next.Enabled ? "ein" : "aus").Compare("Fragen je Tag", $"{old.Daily}", $"{next.Daily}").Compare("Tage", $"{old.Days}", $"{next.Days}")
                .Compare("Internetsuche", old.Web ? "ein" : "aus", next.Web ? "ein" : "aus").Compare("Papierkorb", $"{old.TrashDays}", $"{next.TrashDays}").Compare("Euro je Benutzer", $"{old.MonthlyUser:0}", $"{next.MonthlyUser:0}").Compare("Euro für alle", $"{old.MonthlyAll:0}", $"{next.MonthlyAll:0}");
            await audit.WriteAsync("settings.ai", null, next.Enabled ? "eingeschaltet" : "ausgeschaltet", ct);
        }
        Message = "Gespeichert.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSwitchAsync(Guid id, bool on, CancellationToken ct)
    {
        if (await db.AiProviders.FirstOrDefaultAsync(p => p.Id == id, ct) is not { } row) return RedirectToPage();
        if (on && AiStore.Read(row).Problem(AiTemplate.Of(row.Template)) is { } problem) { Failed = problem; return RedirectToPage(); }
        if (row.Enabled != on)
        {
            row.Enabled = on;
            await db.SaveChangesAsync(ct);
            await store.LoadAsync(db, ct);
            await audit.WriteAsync("settings.ai.provider", row.Name, on ? "eingeschaltet" : "ausgeschaltet", ct);
        }
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        if (await db.AiProviders.FirstOrDefaultAsync(p => p.Id == id, ct) is not { } row) return RedirectToPage();
        db.AiProviders.Remove(row);
        await db.SaveChangesAsync(ct);
        await store.LoadAsync(db, ct);
        await audit.WriteAsync("settings.ai.delete", row.Name, ct: ct);
        Message = $"„{row.Name}“ gelöscht.";
        return RedirectToPage();
    }
}
