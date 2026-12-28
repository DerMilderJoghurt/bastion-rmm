using Bastion.Server.CustomFields;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>
/// Werte eigener Felder an Kunde, Standort oder Gerät (ab 0.29.0): setzen, Passwörter einblenden (ab 0.30.0), Verlauf, viele Geräte
/// auf einmal und CSV-Import (ab 0.70.2).
/// </summary>
public sealed class FieldValueModel(BastionDbContext db, UserAccess userAccess, CustomFieldService fields, FieldImport import, AuditLog audit) : PageModel
{
    public const int MaxDevices = 1000;

    public IActionResult OnGet() => NotFound();

    private async Task<FieldTarget?> TargetAsync(string? scope, Guid targetId, CancellationToken ct)
        => (await FieldTarget.LoadAsync(db, await userAccess.GetAsync(ct), scope, [targetId], ct)).FirstOrDefault();

    /// <summary>Im Protokoll ist das Feld das Ziel; Gerät, Standort oder Kunde, wo der Wert steht, gehört als Bezug dazu.</summary>
    private static AuditTarget FieldAt(CustomFieldEntity field, FieldTarget at) => at.Audit with { Type = "customfield", Name = field.Name, Id = field.Id };
    private static string Where(FieldTarget at) => $"{AuditActions.TypeLabel(at.Audit.Type)} {at.Name}";
    private JsonResult Fail(string message) => new(new { ok = false, message });

    private async Task<JsonResult> DeniedAsync(FieldTarget target, CancellationToken ct)
    {
        await audit.WriteAsync("access.denied", target.Audit, "Eigene Felder", ct, "Recht fehlt");
        return Fail("Dafür fehlt dir das Recht.");
    }

    public async Task<IActionResult> OnPostAsync(string? scope, Guid targetId, Guid fieldId, string? value, CancellationToken ct)
    {
        if (await TargetAsync(scope, targetId, ct) is not { } target) return NotFound();
        if (!target.CanEdit) return await DeniedAsync(target, ct);
        var field = await db.CustomFields.AsNoTracking().FirstOrDefaultAsync(f => f.Id == fieldId, ct);
        if (field is null) return Fail("Das Feld gibt es nicht mehr.");
        if (!CustomFieldRules.SettableAt(field, target.Kind) || !(await FieldReach.LoadAsync(db, [field], target.Scope, [targetId], ct)).Covers(field, targetId)) return Fail($"„{field.Name}“ lässt sich hier nicht festlegen.");
        try
        {
            var names = field.Type == "user" ? await CustomFieldService.UsersAsync(db, ct) : null;
            var before = field.Type == "password" ? null : await db.CustomFieldValues.AsNoTracking().Where(v => v.FieldId == field.Id && v.Scope == target.Scope && v.TargetId == targetId).Select(v => v.Value).FirstOrDefaultAsync(ct);
            var saved = await fields.SetAsync(field, target.Scope, targetId, value, userAccess.UserName, ct);
            // Passwörter nie ins Protokoll.
            var display = saved is null ? "" : CustomFieldRules.Display(field, saved.Value, names);
            if (field.Type != "password") audit.Compare(field.Name, before is null ? null : CustomFieldRules.Display(field, before, names), display);
            await audit.WriteAsync(saved is null ? "customfield.clear" : "customfield.value", FieldAt(field, target), Where(target) + (saved is null ? "" : field.Type == "password" ? ": Passwort geändert" : ": " + display), ct);
            return new JsonResult(new
            {
                ok = true, message = saved is null ? $"„{field.Name}“ entfernt." : $"„{field.Name}“ gespeichert.", value = saved?.Value, display, updated = saved?.UpdatedUtc, by = saved?.UpdatedBy,
            });
        }
        catch (ArgumentException e)
        {
            await audit.WriteAsync("customfield.value", FieldAt(field, target), Where(target), ct, field.Type == "password" ? "Passwort zu lang" : e.Message);
            return Fail(e.Message);
        }
    }

    /// <summary>Blendet ein Passwort ein. Nur mit Recht zum Bearbeiten des Ziels; steht im Activity Feed (ohne das Passwort).</summary>
    public async Task<IActionResult> OnPostRevealAsync(string? scope, Guid targetId, Guid fieldId, CancellationToken ct)
    {
        if (await TargetAsync(scope, targetId, ct) is not { } target) return NotFound();
        if (!target.CanEdit) return await DeniedAsync(target, ct);
        var field = await db.CustomFields.AsNoTracking().FirstOrDefaultAsync(f => f.Id == fieldId && f.Type == "password", ct);
        if (field is null) return Fail("Das Feld gibt es nicht mehr.");
        var plain = await fields.RevealAsync(field, targetId, ct);
        if (plain is null) return Fail("Kein Passwort gespeichert oder nicht lesbar.");
        await audit.WriteAsync("customfield.reveal", FieldAt(field, target), Where(target), ct);
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(new { ok = true, value = plain });
    }

    /// <summary>Wer hat das Feld hier wann geändert?</summary>
    public async Task<IActionResult> OnGetHistoryAsync(string? scope, Guid targetId, Guid fieldId, CancellationToken ct)
    {
        if (await TargetAsync(scope, targetId, ct) is null) return NotFound();
        return new JsonResult(new { rows = (await fields.ChangesAsync(fieldId, targetId, ct)).Select(c => new { at = c.AtUtc, by = c.By, before = c.Before, after = c.After }) });
    }

    /// <summary>Felder für „Eigenes Feld setzen“ und den Import, mit dem, was das Fenster zum Eingeben braucht.</summary>
    public async Task<IActionResult> OnGetFieldsAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.DevicesEditFields) && !access.HasAny(Permissions.CustomersEditFields)) return Forbid();
        var list = await CustomFieldService.OrderedAsync(db, ct);
        var users = list.Any(f => f.Field.Type == "user") ? await CustomFieldService.UsersAsync(db, ct) : new Dictionary<Guid, string>();
        return new JsonResult(new
        {
            users = users.OrderBy(u => u.Value, StringComparer.CurrentCultureIgnoreCase).Select(u => new { id = u.Key, name = u.Value }),
            fields = list.Select(f => new
            {
                id = f.Field.Id, name = f.Field.Name, tech = f.Field.TechName, category = f.Category, type = f.Field.Type, targets = f.Field.Targets, targetText = CustomFieldRules.TargetText(f.Field), multiple = f.Field.Multiple,
                options = f.Field.Options.Select(o => new { name = o, color = CustomFieldRules.ColorOf(f.Field, o) }),
            }),
        });
    }

    public sealed record BulkRequest(Guid Field, string? Value, IReadOnlyList<Guid>? Ids);

    /// <summary>Setzt ein Feld bei mehreren Geräten. Leer = eigenen Wert entfernen. Was nicht geht, wird übersprungen und genannt.</summary>
    public async Task<IActionResult> OnPostBulkAsync([FromBody] BulkRequest request, CancellationToken ct)
    {
        var ids = (request.Ids ?? []).Distinct().ToList();
        if (ids.Count is 0 or > MaxDevices) return Fail($"Bitte 1 bis {MaxDevices} Geräte markieren.");
        var field = await db.CustomFields.AsNoTracking().FirstOrDefaultAsync(f => f.Id == request.Field, ct);
        if (field is null) return Fail("Das Feld gibt es nicht mehr.");
        try { await fields.NormalizeAsync(field, request.Value, ct); }
        catch (ArgumentException e) { return Fail(e.Message); }
        var targets = await FieldTarget.LoadAsync(db, await userAccess.GetAsync(ct), "device", ids, ct);
        var reach = await FieldReach.LoadAsync(db, [field], "device", ids, ct);
        var rows = new List<(FieldTarget Target, string? Error)>();
        foreach (var target in targets.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var error = !target.CanEdit ? "Kein Recht" : !CustomFieldRules.SettableAt(field, target.Kind) ? $"Feld gilt nicht für {CustomFieldRules.Targets.First(t => t.Key == target.Kind).Label}"
                : !reach.Covers(field, target.Id) ? "Das Feld gibt es dort nicht („Nur bei“)" : null;
            if (error is null)
            {
                var saved = await fields.SetAsync(field, "device", target.Id, request.Value, userAccess.UserName, ct);
                await audit.WriteAsync(saved is null ? "customfield.clear" : "customfield.value", FieldAt(field, target), $"{Where(target)}{(field.Type == "password" && saved is not null ? ": Passwort geändert" : "")}, mit mehreren Geräten zusammen", ct);
            }
            rows.Add((target, error));
        }
        var done = rows.Count(r => r.Error is null);
        return new JsonResult(new
        {
            ok = true, done, skipped = rows.Count - done, message = $"„{field.Name}“ bei {done} {(done == 1 ? "Gerät" : "Geräten")} {(string.IsNullOrWhiteSpace(request.Value) ? "entfernt" : "gesetzt")}.",
            rows = rows.Select(r => new { id = r.Target.Id, name = r.Target.Name, ok = r.Error is null, text = r.Error ?? "Erledigt" }),
        });
    }

    /// <summary>Prüft eine CSV-Datei, ohne etwas zu ändern. Der Browser hat sie schon in Zeilen und Spalten zerlegt.</summary>
    public async Task<IActionResult> OnPostImportCheckAsync([FromBody] ImportRequest request, CancellationToken ct)
    {
        try
        {
            var results = await import.CheckAsync(request, await userAccess.GetAsync(ct), ct);
            return new JsonResult(new
            {
                ok = true,
                changes = results.Sum(r => r.Cells.Count(c => c.Error is null && c.Before != c.After)),
                same = results.Sum(r => r.Cells.Count(c => c.Error is null && c.Before == c.After)),
                rows = results.Select(r => new
                {
                    line = r.Line, key = r.Key, name = r.Target?.Name, customer = r.Target?.Customer, problem = r.Problem,
                    cells = r.Cells.Select(c => new { field = c.Field, before = c.Before, after = c.After, error = c.Error }),
                }),
            });
        }
        catch (ArgumentException e) { return Fail(e.Message); }
    }

    public async Task<IActionResult> OnPostImportAsync([FromBody] ImportRequest request, CancellationToken ct)
    {
        try
        {
            var done = await import.ApplyAsync(request, await userAccess.GetAsync(ct), userAccess.UserName, ct);
            foreach (var (target, names) in done)
                await audit.WriteAsync("customfield.import", target.Audit, string.Join(", ", names), ct);
            return new JsonResult(new { ok = true, targets = done.Count, values = done.Sum(d => d.Fields.Count) });
        }
        catch (ArgumentException e) { return Fail(e.Message); }
    }
}
