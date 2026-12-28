using System.Security.Cryptography;
using Bastion.Server.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.CustomFields;

/// <summary>Wert eines Felds, so wie er für ein Gerät zählt.</summary>
/// <param name="Value">null = nirgends ausgefüllt. Kennwörter im Klartext.</param>
/// <param name="Scope">device, site, customer oder default.</param>
/// <param name="Where">Name von Gerät, Standort oder Kunde.</param>
public sealed record DeviceFieldValue(CustomFieldEntity Field, string? Value, string? Scope, string? Where)
{
    public bool Secret => Field.Type == "password";
}

/// <summary>
/// Werte eigener Felder für Parameter eigener Pakete (ab 0.101.0): am Gerät vor am Standort vor beim Kunden vor dem Standardwert.
/// Anders als in der Anzeige zählt der Kunde auch, wenn das Feld nicht vererbt wird. Wer den Platzhalter einträgt, will genau diesen Wert.
/// </summary>
public static class DeviceFields
{
    public static async Task<Dictionary<string, DeviceFieldValue>> LoadAsync(BastionDbContext db, IDataProtectionProvider protection, IReadOnlyCollection<string> names, Guid device, CancellationToken ct)
    {
        Dictionary<string, DeviceFieldValue> result = new(StringComparer.OrdinalIgnoreCase);
        if (names.Count == 0) return result;
        var wanted = names.Select(n => n.ToLowerInvariant()).ToList();
        var fields = await db.CustomFields.AsNoTracking().Where(f => wanted.Contains(f.TechName.ToLower())).ToListAsync(ct);
        if (fields.Count == 0) return result;
        var at = await db.Agents.AsNoTracking().Where(a => a.Id == device).Select(a => new { a.OsPlatform, a.DeviceType, a.DeviceTypeOverride, a.Hostname, a.SiteId, Site = a.Site!.Name, Customer = (Guid?)a.Site.CustomerId, CustomerName = a.Site.Customer!.Name }).FirstOrDefaultAsync(ct);
        if (at is null) return result;
        List<(string Scope, string Kind, Guid Id, string Name)> places = [("device", CustomFieldRules.KindOf(new AgentEntity { OsPlatform = at.OsPlatform, DeviceType = at.DeviceType, DeviceTypeOverride = at.DeviceTypeOverride }), device, at.Hostname)];
        if (at.SiteId is { } site) places.Add(("site", "site", site, at.Site));
        if (at.Customer is { } customer) places.Add(("customer", "customer", customer, at.CustomerName));
        var (ids, targets) = (fields.Select(f => f.Id).ToList(), places.Select(p => p.Id).ToList());
        var values = await db.CustomFieldValues.AsNoTracking().Where(v => ids.Contains(v.FieldId) && targets.Contains(v.TargetId)).ToDictionaryAsync(v => (v.FieldId, v.TargetId), v => v.Value, ct);
        Dictionary<string, FieldReach> reach = [];
        foreach (var p in places) reach[p.Scope] = await FieldReach.LoadAsync(db, fields, p.Scope, [p.Id], ct);
        var users = fields.Exists(f => f.Type == "user") ? await CustomFieldService.UsersAsync(db, ct) : null;
        foreach (var f in fields)
        {
            DeviceFieldValue found = new(f, f.DefaultValue.Length > 0 && f.Type != "password" ? Plain(f, f.DefaultValue) : null, f.DefaultValue.Length > 0 ? "default" : null, null);
            foreach (var p in places)
                if (CustomFieldRules.SettableAt(f, p.Kind) && reach[p.Scope].Covers(f, p.Id) && values.TryGetValue((f.Id, p.Id), out var value) && Plain(f, value) is { Length: > 0 } text)
                {
                    found = new(f, text, p.Scope, p.Name);
                    break;
                }
            result[f.TechName] = found;
        }
        return result;

        string? Plain(CustomFieldEntity f, string value)
        {
            if (f.Type == "user") return CustomFieldRules.Display(f, value, users);
            if (f.Type == "list") return CustomFieldRules.Display(f, value);
            if (f.Type != "password") return value;
            try { return protection.CreateProtector(CustomFieldService.PasswordPurpose).Unprotect(value); }
            catch (CryptographicException) { return null; }
        }
    }
}
