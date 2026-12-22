using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.CustomFields;

/// <summary>Eine Zeile im Abschnitt „Eigene Felder“ von Kunde, Standort oder Gerät.</summary>
/// <param name="Own">Hier festgelegter Wert, leer = nicht festgelegt.</param>
/// <param name="Inherited">Wert, der ohne eigenen Wert gilt (Standard, Kunde oder Standort), samt Herkunft.</param>
public sealed record CustomFieldRow(CustomFieldEntity Field, string Own, string? Inherited, string? InheritedFrom);

/// <summary>Daten für den Abschnitt „Eigene Felder“.</summary>
public sealed record CustomFieldPanel(string Scope, Guid TargetId, bool CanEdit, IReadOnlyList<CustomFieldRow> Rows);

/// <summary>Werte eigener Felder laden und setzen (ab 0.29.0).</summary>
public sealed class CustomFieldService(BastionDbContext db)
{
    /// <summary>Abschnitt für ein Ziel. <paramref name="customerId"/> und <paramref name="siteId"/> sind die übergeordneten Ebenen.</summary>
    /// <param name="osPlatform">Nur bei Geräten: Felder für eine andere Plattform werden ausgeblendet.</param>
    public async Task<CustomFieldPanel> PanelAsync(string scope, Guid targetId, Guid? customerId, Guid? siteId, bool canEdit, CancellationToken ct, string? osPlatform = null)
    {
        var fields = (await db.CustomFields.AsNoTracking().OrderBy(f => f.Name).ToListAsync(ct))
            .Where(f => CustomFieldRules.SettableAt(f, scope) && (scope != "device" || CustomFieldRules.AppliesTo(f, osPlatform))).ToList();
        if (fields.Count == 0) return new CustomFieldPanel(scope, targetId, canEdit, []);
        var ids = new List<Guid> { targetId };
        if (customerId is { } c) ids.Add(c);
        if (siteId is { } s) ids.Add(s);
        var values = await db.CustomFieldValues.AsNoTracking().Where(v => ids.Contains(v.TargetId)).ToListAsync(ct);
        string? Get(Guid field, Guid? target) => target is null ? null : values.FirstOrDefault(v => v.FieldId == field && v.TargetId == target)?.Value;

        var rows = fields.Select(f =>
        {
            // Übergeordnete Ebenen vom genauesten zum allgemeinsten.
            (string? Value, string From) inherited = (null, "");
            if (scope == "device" && Get(f.Id, siteId) is { } sv) inherited = (sv, "Standort");
            else if (scope is "device" or "site" && Get(f.Id, customerId) is { } cv) inherited = (cv, "Kunde");
            else if (f.DefaultValue.Length > 0) inherited = (f.DefaultValue, "Standard");
            return new CustomFieldRow(f, Get(f.Id, targetId) ?? "",
                inherited.Value is null ? null : CustomFieldRules.Display(f, inherited.Value), inherited.Value is null ? null : inherited.From);
        }).ToList();
        return new CustomFieldPanel(scope, targetId, canEdit, rows);
    }

    /// <summary>Setzt oder löscht (leerer Wert) einen Wert. Gibt den gespeicherten Wert zurück.</summary>
    public async Task<string> SetAsync(CustomFieldEntity field, string scope, Guid targetId, string? raw, CancellationToken ct)
    {
        var value = CustomFieldRules.Normalize(field, raw);
        var row = await db.CustomFieldValues.FirstOrDefaultAsync(v => v.FieldId == field.Id && v.TargetId == targetId, ct);
        if (value.Length == 0)
        {
            if (row is not null) db.CustomFieldValues.Remove(row);
        }
        else if (row is null)
            db.CustomFieldValues.Add(new CustomFieldValueEntity { FieldId = field.Id, Scope = scope, TargetId = targetId, Value = value, UpdatedUtc = DateTimeOffset.UtcNow });
        else
        {
            row.Value = value;
            row.UpdatedUtc = DateTimeOffset.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        return value;
    }

    /// <summary>Werte eines gelöschten Kunden, Standorts oder Geräts entfernen.</summary>
    public Task RemoveTargetAsync(Guid targetId, CancellationToken ct)
        => db.CustomFieldValues.Where(v => v.TargetId == targetId).ExecuteDeleteAsync(ct);
}
