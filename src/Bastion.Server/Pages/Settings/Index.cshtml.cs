using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.CustomFields;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Verwaltung der eigenen Felder (ab 0.29.0).</summary>
[RequirePermission(Permissions.CustomFieldsManage)]
public sealed class IndexModel(BastionDbContext db, AuditLog audit, UserAccess users) : PageModel
{
    public sealed record Row(CustomFieldEntity Field, string? Category, int Values, int Rules);
    public sealed record CategoryRow(CustomFieldCategoryEntity Category, int Fields);

    public IReadOnlyList<Row> Fields { get; private set; } = [];
    public IReadOnlyList<CategoryRow> Categories { get; private set; } = [];
    public string? Message { get; private set; }
    public string? Error { get; private set; }

    public async Task OnGetAsync(string? msg, CancellationToken ct)
    {
        Message = msg;
        await LoadAsync(ct);
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        var categories = await db.CustomFieldCategories.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);
        var names = categories.ToDictionary(c => c.Id, c => c.Name);
        var fields = await db.CustomFields.AsNoTracking().OrderBy(f => f.Name).ToListAsync(ct);
        var counts = await db.CustomFieldValues.GroupBy(v => v.FieldId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var usage = await RuleUsageAsync(ct);
        Fields = fields.Select(f => new Row(f, f.CategoryId is { } c ? names.GetValueOrDefault(c) : null,
            counts.GetValueOrDefault(f.Id), usage.GetValueOrDefault(f.Id)?.Count ?? 0)).ToList();
        Categories = categories.Select(c => new CategoryRow(c, fields.Count(f => f.CategoryId == c.Id))).ToList();
    }

    /// <summary>
    /// Wo ein Feld einen eigenen Wert hat (ab 0.36.0): Kunden, Standorte und Geräte, die der Benutzer sehen darf.
    /// Passwörter erscheinen nur als Punkte.
    /// </summary>
    public async Task<IActionResult> OnGetUsageAsync(Guid id, CancellationToken ct)
    {
        var field = await db.CustomFields.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, ct);
        if (field is null) return NotFound();
        var access = await users.GetAsync(ct);
        var values = await db.CustomFieldValues.AsNoTracking().Where(v => v.FieldId == id).ToListAsync(ct);
        var ids = values.Select(v => v.TargetId).ToList();
        var customers = await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.CustomersView)
            .Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var custView = access.CustomerIds(Permissions.CustomersView)?.ToList();
        var sites = await db.Sites.AsNoTracking().Where(s => ids.Contains(s.Id) && (custView == null || custView.Contains(s.CustomerId)))
            .Select(s => new { s.Id, s.Name, Customer = s.Customer!.Name }).ToDictionaryAsync(s => s.Id, ct);
        var devices = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView).Where(a => ids.Contains(a.Id))
            .Select(a => new { a.Id, a.Hostname, Site = a.Site == null ? null : a.Site.Name, Customer = a.Site == null ? null : a.Site.Customer!.Name })
            .ToDictionaryAsync(a => a.Id, ct);
        var network = await NetworkDevices.NetworkDeviceService.Filter(db.NetworkDevices.AsNoTracking().Include(d => d.Customer).Include(d => d.Site), access)
            .Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        string Show(string v) => field.Type == "password" ? "••••••••" : CustomFieldRules.Display(field, v);
        var rows = new List<object>();
        foreach (var v in values)
        {
            switch (v.Scope)
            {
                case "customer" when customers.TryGetValue(v.TargetId, out var c):
                    rows.Add(new { scope = "customer", name = c, context = "", href = $"/customers/{v.TargetId}", value = Show(v.Value), updated = v.UpdatedUtc });
                    break;
                case "site" when sites.TryGetValue(v.TargetId, out var st):
                    rows.Add(new { scope = "site", name = st.Name, context = st.Customer, href = $"/sites/{v.TargetId}", value = Show(v.Value), updated = v.UpdatedUtc });
                    break;
                case "device" when devices.TryGetValue(v.TargetId, out var d):
                    rows.Add(new { scope = "device", name = d.Hostname, context = d.Customer is null ? "nicht zugeordnet" : $"{d.Customer} · {d.Site}", href = $"/devices/{v.TargetId}", value = Show(v.Value), updated = v.UpdatedUtc });
                    break;
                case "device" when network.TryGetValue(v.TargetId, out var n):
                    rows.Add(new { scope = "device", name = n.Name, context = $"{n.Customer!.Name}{(n.Site is null ? "" : " · " + n.Site.Name)}", href = $"/network-devices/{v.TargetId}", value = Show(v.Value), updated = v.UpdatedUtc });
                    break;
            }
        }
        return new JsonResult(new { field = field.Name, total = values.Count, hidden = values.Count - rows.Count, rows });
    }

    /// <summary>Welche Regeln ein Feld im Filter verwenden.</summary>
    private async Task<Dictionary<Guid, List<string>>> RuleUsageAsync(CancellationToken ct)
    {
        var result = new Dictionary<Guid, List<string>>();
        foreach (var r in await db.AssignmentRules.AsNoTracking().Select(r => new { r.Name, r.FilterJson }).ToListAsync(ct))
            foreach (var key in AssignmentFilter.Parse(r.FilterJson).Descendants().Where(n => n.Field == "custom").Select(n => n.Key).Distinct())
                if (Guid.TryParse(key, out var id))
                    (result.TryGetValue(id, out var l) ? l : result[id] = []).Add(r.Name);
        return result;
    }

    public sealed record FieldInput(Guid? Id, Guid? CategoryId, string? TechName, string? Name, string? Type, string? Target,
        string? Platform, string? Mask, string? Options, string? DefaultValue, string? Description);

    public async Task<IActionResult> OnPostSaveAsync([FromForm] FieldInput input, CancellationToken ct)
    {
        var name = Validation.Clean(input.Name, 100);
        var tech = Validation.Clean(input.TechName, 64);
        if (name.Length == 0) return await FailAsync("Bitte einen Anzeigenamen angeben.");
        if (!CustomFieldRules.ValidTechName(tech))
            return await FailAsync("Der technische Name beginnt mit einem Buchstaben und enthält nur Buchstaben, Ziffern, _ oder -.");
        CustomFieldEntity? field;
        if (input.Id is { } existing)
        {
            field = await db.CustomFields.FirstOrDefaultAsync(f => f.Id == existing, ct);
            if (field is null) return await FailAsync("Das Feld gibt es nicht mehr.");
        }
        else
        {
            if (input.Type is null || !CustomFieldRules.Types.ContainsKey(input.Type)) return await FailAsync("Bitte einen Typ wählen.");
            field = new CustomFieldEntity { Id = Guid.CreateVersion7(), Type = input.Type, CreatedUtc = DateTimeOffset.UtcNow };
        }
        if (input.Target is null || !CustomFieldRules.Targets.ContainsKey(input.Target)) return await FailAsync("Bitte ein Ziel wählen.");
        var platform = input.Target == "device" && input.Platform is { } p && CustomFieldRules.Platforms.ContainsKey(p) ? p : "all";
        if (input.CategoryId is { } cat && !await db.CustomFieldCategories.AnyAsync(c => c.Id == cat, ct))
            return await FailAsync("Die Kategorie gibt es nicht mehr.");
        if (await db.CustomFields.AnyAsync(f => f.Id != field.Id && f.TechName.ToLower() == tech.ToLower(), ct))
            return await FailAsync($"Den technischen Namen „{tech}“ hat schon ein anderes Feld.");
        var opts = field.Type == "list" ? CustomFieldRules.ParseOptions(input.Options) : [];
        if (field.Type == "list" && opts.Count == 0) return await FailAsync("Eine Auswahl braucht mindestens einen Eintrag.");
        var mask = field.Type == "text" ? (input.Mask ?? "").Trim() : "";
        if (mask.Length > 300) mask = mask[..300];
        if (CustomFieldRules.CheckMask(mask) is { } maskError) return await FailAsync(maskError);

        var old = $"{field.Name} [{field.TechName}], Ziel {field.Target}, Plattform {field.Platform}, Standard: {field.DefaultValue}";
        field.Name = name;
        field.TechName = tech;
        field.CategoryId = input.CategoryId;
        field.Target = input.Target;
        field.Platform = platform;
        field.Mask = mask;
        field.Options = opts;
        try { field.DefaultValue = field.Type == "password" ? "" : CustomFieldRules.Normalize(field, input.DefaultValue); }
        catch (ArgumentException e) { return await FailAsync("Standardwert: " + e.Message); }
        field.Description = Validation.Clean(input.Description, 500);
        if (input.Id is null) db.CustomFields.Add(field);
        else
        {
            // Ziel verkleinert (z. B. Gerät → Kunde): Werte an Ebenen, die nicht mehr passen, entfernen.
            var stale = await db.CustomFieldValues.Where(v => v.FieldId == field.Id).ToListAsync(ct);
            db.CustomFieldValues.RemoveRange(stale.Where(v => !CustomFieldRules.SettableAt(field, v.Scope)));
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(input.Id is null ? "customfield.create" : "customfield.update", field,
            input.Id is null ? $"{CustomFieldRules.Types[field.Type]}, Ziel {CustomFieldRules.Targets[field.Target]}, Standard: {field.DefaultValue}" : $"vorher: {old}", ct);
        return RedirectToPage(new { msg = input.Id is null ? $"„{field.Name}“ angelegt." : $"„{field.Name}“ gespeichert." });
    }

    public async Task<IActionResult> OnPostCategoryAsync(Guid? id, string? name, CancellationToken ct)
    {
        var clean = Validation.Clean(name, 100);
        if (clean.Length == 0) return await FailAsync("Bitte einen Namen für die Kategorie angeben.");
        if (await db.CustomFieldCategories.AnyAsync(c => c.Id != id && c.Name.ToLower() == clean.ToLower(), ct))
            return await FailAsync($"Eine Kategorie „{clean}“ gibt es schon.");
        if (id is { } existing)
        {
            var cat = await db.CustomFieldCategories.FirstOrDefaultAsync(c => c.Id == existing, ct);
            if (cat is null) return await FailAsync("Die Kategorie gibt es nicht mehr.");
            var old = cat.Name;
            cat.Name = clean;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("customfield.category", clean, $"umbenannt, vorher: {old}", ct);
            return RedirectToPage(new { msg = $"Kategorie „{clean}“ gespeichert." });
        }
        db.CustomFieldCategories.Add(new CustomFieldCategoryEntity { Id = Guid.CreateVersion7(), Name = clean, CreatedUtc = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("customfield.category", clean, "angelegt", ct);
        return RedirectToPage(new { msg = $"Kategorie „{clean}“ angelegt." });
    }

    public async Task<IActionResult> OnPostDeleteCategoryAsync(Guid id, CancellationToken ct)
    {
        var cat = await db.CustomFieldCategories.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (cat is null) return RedirectToPage();
        db.CustomFieldCategories.Remove(cat);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("customfield.category", cat.Name, "gelöscht, Felder ohne Kategorie", ct);
        return RedirectToPage(new { msg = $"Kategorie „{cat.Name}“ gelöscht. Ihre Felder stehen jetzt unter „Ohne Kategorie“." });
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        var field = await db.CustomFields.FirstOrDefaultAsync(f => f.Id == id, ct);
        if (field is null) return RedirectToPage();
        var usage = await RuleUsageAsync(ct);
        if (usage.TryGetValue(id, out var rules))
            return await FailAsync($"„{field.Name}“ wird noch in {string.Join(", ", rules.Distinct().Take(5).Select(r => $"„{r}“"))} verwendet. Erst dort entfernen.");
        db.CustomFields.Remove(field);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("customfield.delete", field, ct: ct);
        return RedirectToPage(new { msg = $"„{field.Name}“ gelöscht." });
    }

    private async Task<IActionResult> FailAsync(string message)
    {
        Error = message;
        await LoadAsync(HttpContext.RequestAborted);
        return Page();
    }
}
