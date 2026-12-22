using Bastion.Server.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.CustomFields;

/// <summary>Eine Zeile im Abschnitt „Eigene Felder“ von Kunde, Standort oder Gerät.</summary>
/// <param name="Own">Hier festgelegter Wert zum Bearbeiten, leer = nicht festgelegt. Bei Passwörtern immer leer.</param>
/// <param name="OwnSet">Ob hier ein Wert festgelegt ist (auch bei Passwörtern).</param>
/// <param name="Updated">Zeitpunkt der letzten Änderung des eigenen Werts.</param>
/// <param name="Inherited">Anzeige des Werts, der ohne eigenen Wert gilt (Standard, Kunde oder Standort).</param>
/// <param name="InheritedTarget">Ebene, von der der geerbte Wert kommt (zum Einblenden von Passwörtern), null = Standardwert.</param>
public sealed record CustomFieldRow(CustomFieldEntity Field, string Own, bool OwnSet, DateTimeOffset? Updated,
    string? Inherited, string? InheritedFrom, string? InheritedScope, Guid? InheritedTarget);

/// <summary>Daten für den Abschnitt „Eigene Felder“.</summary>
public sealed record CustomFieldPanel(string Scope, Guid TargetId, bool CanEdit, IReadOnlyList<CustomFieldRow> Rows);

/// <summary>Werte eigener Felder laden und setzen (ab 0.29.0). Passwörter liegen verschlüsselt in der Datenbank (ab 0.30.0).</summary>
public sealed class CustomFieldService(BastionDbContext db, IDataProtectionProvider dataProtection)
{
    private IDataProtector Protector => dataProtection.CreateProtector("Bastion.CustomFields.Password.v1");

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
        CustomFieldValueEntity? Get(Guid field, Guid? target) => target is null ? null : values.FirstOrDefault(v => v.FieldId == field && v.TargetId == target);

        var rows = fields.Select(f =>
        {
            // Übergeordnete Ebenen vom genauesten zum allgemeinsten.
            (string? Value, string From, string? Scope, Guid? Target) inherited = (null, "", null, null);
            if (scope == "device" && Get(f.Id, siteId) is { } sv) inherited = (sv.Value, "Standort", "site", siteId);
            else if (scope is "device" or "site" && Get(f.Id, customerId) is { } cv) inherited = (cv.Value, "Kunde", "customer", customerId);
            else if (f.DefaultValue.Length > 0) inherited = (f.DefaultValue, "Standard", null, null);
            var own = Get(f.Id, targetId);
            return new CustomFieldRow(f, own is null || f.Type == "password" ? "" : own.Value, own is not null, own?.UpdatedUtc,
                inherited.Value is null ? null : CustomFieldRules.Display(f, inherited.Value), inherited.Value is null ? null : inherited.From,
                inherited.Scope, inherited.Target);
        }).ToList();
        return new CustomFieldPanel(scope, targetId, canEdit, rows);
    }

    /// <summary>Setzt oder löscht (leerer Wert) einen Wert. Gibt den gespeicherten Wert zurück (bei Passwörtern den Klartext nicht).</summary>
    public async Task<(string Value, DateTimeOffset? Updated)> SetAsync(CustomFieldEntity field, string scope, Guid targetId, string? raw, CancellationToken ct)
    {
        var value = CustomFieldRules.Normalize(field, raw);
        var stored = field.Type == "password" && value.Length > 0 ? Protector.Protect(value) : value;
        var row = await db.CustomFieldValues.FirstOrDefaultAsync(v => v.FieldId == field.Id && v.TargetId == targetId, ct);
        var now = DateTimeOffset.UtcNow;
        if (value.Length == 0)
        {
            if (row is not null) db.CustomFieldValues.Remove(row);
        }
        else if (row is null)
            db.CustomFieldValues.Add(new CustomFieldValueEntity { FieldId = field.Id, Scope = scope, TargetId = targetId, Value = stored, UpdatedUtc = now });
        else
        {
            row.Value = stored;
            row.UpdatedUtc = now;
        }
        await db.SaveChangesAsync(ct);
        return (field.Type == "password" ? "" : value, value.Length == 0 ? null : now);
    }

    /// <summary>Klartext eines gespeicherten Passworts, null = nicht festgelegt oder nicht lesbar.</summary>
    public async Task<string?> RevealAsync(CustomFieldEntity field, Guid targetId, CancellationToken ct)
    {
        var stored = await db.CustomFieldValues.AsNoTracking().Where(v => v.FieldId == field.Id && v.TargetId == targetId)
            .Select(v => v.Value).FirstOrDefaultAsync(ct);
        if (stored is null) return null;
        if (field.Type != "password") return stored;
        try { return Protector.Unprotect(stored); }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
    }

    /// <summary>Werte eines gelöschten Kunden, Standorts oder Geräts entfernen.</summary>
    public Task RemoveTargetAsync(Guid targetId, CancellationToken ct)
        => db.CustomFieldValues.Where(v => v.TargetId == targetId).ExecuteDeleteAsync(ct);
}
