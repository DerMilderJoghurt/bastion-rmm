using Bastion.Server.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.CustomFields;

/// <summary>Eine Zeile im Abschnitt „Eigene Felder“ von Kunde, Standort oder Gerät.</summary>
/// <param name="Own">Hier festgelegter Wert, null = nicht festgelegt. Bei Passwörtern leer.</param>
/// <param name="Inherited">Wert, der hier ohne eigenen gilt, weil das Feld ihn vererbt. Bei Passwörtern leer.</param>
/// <param name="CanSet">false = das Feld gibt es hier nicht, nur der geerbte Wert steht da.</param>
/// <param name="Run">Letzter Lauf des Feld-Skripts auf diesem Gerät.</param>
public sealed record CustomFieldRow(CustomFieldEntity Field, string? Category, CustomFieldValueEntity? Own, InheritedValue? Inherited, bool CanSet, CustomFieldRunEntity? Run);

/// <summary>Daten für den Abschnitt „Eigene Felder“.</summary>
/// <param name="Kind">Geräteart, sonst wie <paramref name="Scope"/>.</param>
public sealed record CustomFieldPanel(string Scope, Guid TargetId, string Kind, bool CanEdit, IReadOnlyList<CustomFieldRow> Rows, IReadOnlyDictionary<Guid, string> Users);

/// <summary>Werte eigener Felder laden und setzen (ab 0.29.0). Passwörter liegen verschlüsselt in der Datenbank (ab 0.30.0).</summary>
public sealed class CustomFieldService(BastionDbContext db, IDataProtectionProvider dataProtection)
{
    /// <summary>So viele Änderungen bleiben je Feld und Gerät, Standort oder Kunde stehen.</summary>
    public const int KeepChanges = 100;

    internal const string PasswordPurpose = "Bastion.CustomFields.Password.v1";
    private IDataProtector Protector => dataProtection.CreateProtector(PasswordPurpose);

    /// <summary>Namen für Felder vom Typ „Bastion-Benutzer“.</summary>
    public static async Task<IReadOnlyDictionary<Guid, string>> UsersAsync(BastionDbContext db, CancellationToken ct)
        => await db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.DisplayName.Length > 0 ? u.DisplayName : u.Username, ct);

    /// <summary>Alle Felder in der Reihenfolge der Einstellungen: nach Kategorie, darin nach Platz. Ohne Kategorie zuletzt.</summary>
    public static async Task<List<(CustomFieldEntity Field, string? Category)>> OrderedAsync(BastionDbContext db, CancellationToken ct)
    {
        var categories = await db.CustomFieldCategories.AsNoTracking().ToDictionaryAsync(c => c.Id, ct);
        return [.. (await db.CustomFields.AsNoTracking().ToListAsync(ct))
            .Select(f => (Field: f, Category: f.CategoryId is { } c ? categories.GetValueOrDefault(c) : null))
            .OrderBy(x => x.Category is null).ThenBy(x => x.Category?.Position).ThenBy(x => x.Category?.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.Field.Position).ThenBy(x => x.Field.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => (x.Field, x.Category?.Name))];
    }

    /// <summary>Abschnitt für ein Ziel: die Felder, die dort eingeschaltet sind, und was Standort und Kunde vererben.</summary>
    /// <param name="kind">Bei Geräten die Geräteart, sonst wie <paramref name="scope"/>.</param>
    public async Task<CustomFieldPanel> PanelAsync(string scope, Guid targetId, string kind, bool canEdit, CancellationToken ct)
    {
        var fields = await OrderedAsync(db, ct);
        var here = await HereAsync(fields.Select(f => f.Field), scope, targetId, kind, ct);
        var inherited = await FieldInheritance.LoadAsync(db, fields.Select(f => f.Field), scope, [targetId], ct);
        fields.RemoveAll(f => !here.Contains(f.Field.Id) && !inherited.ContainsKey((targetId, f.Field.Id)));
        var values = here.Count == 0 ? [] : await db.CustomFieldValues.AsNoTracking().Where(v => v.TargetId == targetId && here.Contains(v.FieldId)).ToDictionaryAsync(v => v.FieldId, ct);
        var runs = scope == "device" && fields.Any(f => f.Field.ScriptWindows.Length + f.Field.ScriptUnix.Length > 0)
            ? await db.CustomFieldRuns.AsNoTracking().Where(r => r.AgentId == targetId).ToDictionaryAsync(r => r.FieldId, ct) : [];
        var rows = fields.Select(x =>
        {
            var (own, above) = (values.GetValueOrDefault(x.Field.Id), inherited.GetValueOrDefault((targetId, x.Field.Id)));
            if (x.Field.Type == "password") (own, above) = (own is null ? null : new() { FieldId = own.FieldId, UpdatedBy = own.UpdatedBy, UpdatedUtc = own.UpdatedUtc }, above is null ? null : above with { Value = "" });
            return new CustomFieldRow(x.Field, x.Category, own, above, here.Contains(x.Field.Id), here.Contains(x.Field.Id) ? runs.GetValueOrDefault(x.Field.Id) : null);
        }).ToList();
        return new(scope, targetId, kind, canEdit, rows, fields.Any(f => f.Field.Type == "user") ? await UsersAsync(db, ct) : new Dictionary<Guid, string>());
    }

    /// <summary>Felder, die sich an diesem Ziel festlegen lassen: Es ist als Ziel an und fällt unter „Nur bei“.</summary>
    private async Task<HashSet<Guid>> HereAsync(IEnumerable<CustomFieldEntity> fields, string scope, Guid targetId, string kind, CancellationToken ct)
    {
        var list = fields.Where(f => CustomFieldRules.SettableAt(f, kind)).ToList();
        var reach = await FieldReach.LoadAsync(db, list, scope, [targetId], ct);
        return [.. list.Where(f => reach.Covers(f, targetId)).Select(f => f.Id)];
    }

    /// <summary>Namen der Pflichtfelder, die an diesem Gerät noch keinen Wert haben, auch keinen geerbten.</summary>
    public async Task<IReadOnlyList<string>> MissingAsync(Guid device, string kind, CancellationToken ct)
    {
        var open = (await db.CustomFields.AsNoTracking().Where(f => f.Required && f.Targets.Contains(kind) && !db.CustomFieldValues.Any(v => v.FieldId == f.Id && v.TargetId == device)).OrderBy(f => f.Name).ToListAsync(ct)).Where(Misses).ToList();
        if (open.Count == 0) return [];
        var here = await HereAsync(open, "device", device, kind, ct);
        var inherited = await FieldInheritance.LoadAsync(db, open, "device", [device], ct);
        return [.. open.Where(f => here.Contains(f.Id) && !inherited.ContainsKey((device, f.Id))).Select(f => f.Name)];
    }

    /// <summary>Fehlt an einem Pflichtfeld etwas, solange dort weder ein eigener noch ein geerbter Wert steht?</summary>
    internal static bool Misses(CustomFieldEntity f) => f.Required && f.DefaultValue.Length == 0;

    /// <summary>Macht aus einer Eingabe den Wert, wie er gespeichert wird. Wirft <see cref="ArgumentException"/>, wenn sie nicht passt.</summary>
    public async Task<string> NormalizeAsync(CustomFieldEntity field, string? raw, CancellationToken ct)
    {
        if (field.Type != "user" || string.IsNullOrWhiteSpace(raw)) return CustomFieldRules.Normalize(field, raw);
        var text = raw.Trim();
        var id = Guid.TryParse(text, out var guid) ? guid : Guid.Empty;
        // Beim CSV-Import steht dort ein Name.
        var user = await db.Users.AsNoTracking().Where(u => u.Id == id || u.Username.ToLower() == text.ToLower() || u.DisplayName.ToLower() == text.ToLower()).Select(u => u.Id).Take(2).ToListAsync(ct);
        return user.Count == 1 ? user[0].ToString() : throw new ArgumentException($"„{text}“ ist kein Benutzer von Bastion.");
    }

    /// <summary>Setzt oder löscht (leerer Wert) einen Wert und hält die Änderung im Verlauf fest. Ergebnis: der neue Stand (Passwörter leer), null = entfernt.</summary>
    /// <param name="scripted">Vom Skript des Felds. Ein von Hand gesetzter Wert bleibt dann stehen.</param>
    public async Task<CustomFieldValueEntity?> SetAsync(CustomFieldEntity field, string scope, Guid targetId, string? raw, string by, CancellationToken ct, bool scripted = false, bool again = false)
    {
        var value = await NormalizeAsync(field, raw, ct);
        CustomFieldChangeEntity? change = null;
        var secret = field.Type == "password";
        var row = await db.CustomFieldValues.FirstOrDefaultAsync(v => v.FieldId == field.Id && v.TargetId == targetId, ct);
        if (scripted && row is { Scripted: false }) return row;
        var before = row?.Value;
        var same = !secret && (before ?? "") == value;
        if (value.Length == 0)
        {
            if (row is not null) db.CustomFieldValues.Remove(row);
        }
        else
        {
            if (row is null) db.CustomFieldValues.Add(row = new CustomFieldValueEntity { FieldId = field.Id, Scope = scope, TargetId = targetId });
            row.Value = secret ? Protector.Protect(value) : value;
            if (!same || row.Scripted != scripted) (row.UpdatedUtc, row.UpdatedBy) = (DateTimeOffset.UtcNow, Clip(by, 200));
            row.Scripted = scripted;
        }
        if (!same)
        {
            var users = field.Type == "user" ? await UsersAsync(db, ct) : null;
            string? Show(string? v) => string.IsNullOrEmpty(v) ? null : secret ? "" : CustomFieldRules.Display(field, v, users);
            db.CustomFieldChanges.Add(change = new() { FieldId = field.Id, TargetId = targetId, AtUtc = DateTimeOffset.UtcNow, By = Clip(by, 200), Before = Show(before), After = Show(value) });
        }
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (!again && (ex is DbUpdateConcurrencyException || ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation }))
        {
            // Jemand anderes hat denselben Wert im selben Augenblick gesetzt oder entfernt: noch einmal auf dessen Stand.
            if (row is not null) db.Entry(row).State = EntityState.Detached;
            if (change is not null) db.Entry(change).State = EntityState.Detached;
            return await SetAsync(field, scope, targetId, raw, by, ct, scripted, again: true);
        }
        if (!same)
            await db.CustomFieldChanges.Where(c => c.FieldId == field.Id && c.TargetId == targetId && c.Id < db.CustomFieldChanges.Where(x => x.FieldId == field.Id && x.TargetId == targetId)
                .OrderByDescending(x => x.Id).Skip(KeepChanges - 1).Select(x => x.Id).FirstOrDefault()).ExecuteDeleteAsync(ct);
        if (value.Length == 0) return null;
        db.Entry(row!).State = EntityState.Detached;
        if (secret) row!.Value = "";
        return row;
    }

    /// <summary>Übernimmt den Wert eines anderen Geräts. Ein Passwort bleibt dabei verschlüsselt, wie es ist (ab 0.114.0).</summary>
    public async Task CopyAsync(CustomFieldEntity field, CustomFieldValueEntity value, Guid targetId, string by, CancellationToken ct)
    {
        var secret = field.Type == "password";
        if (!secret) { await SetAsync(field, value.Scope, targetId, value.Value, by, ct); return; }
        if (await db.CustomFieldValues.AnyAsync(v => v.FieldId == field.Id && v.TargetId == targetId, ct)) return;
        var now = DateTimeOffset.UtcNow;
        db.CustomFieldValues.Add(new() { FieldId = field.Id, Scope = value.Scope, TargetId = targetId, Value = value.Value, UpdatedBy = Clip(by, 200), UpdatedUtc = now });
        db.CustomFieldChanges.Add(new() { FieldId = field.Id, TargetId = targetId, AtUtc = now, By = Clip(by, 200), Before = null, After = "" });
        await db.SaveChangesAsync(ct);
    }

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max];

    /// <summary>Verlauf eines Felds an einer Stelle, das Neueste zuerst.</summary>
    public Task<List<CustomFieldChangeEntity>> ChangesAsync(Guid field, Guid targetId, CancellationToken ct)
        => db.CustomFieldChanges.AsNoTracking().Where(c => c.FieldId == field && c.TargetId == targetId).OrderByDescending(c => c.Id).Take(KeepChanges).ToListAsync(ct);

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

    /// <summary>Werte und Verlauf gelöschter Kunden, Standorte oder Geräte entfernen.</summary>
    public static async Task RemoveTargetsAsync(BastionDbContext db, IReadOnlyCollection<Guid> targets, CancellationToken ct)
    {
        await db.CustomFieldValues.Where(v => targets.Contains(v.TargetId)).ExecuteDeleteAsync(ct);
        await db.CustomFieldChanges.Where(v => targets.Contains(v.TargetId)).ExecuteDeleteAsync(ct);
    }
}
