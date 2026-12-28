using System.Text.Json;
using Bastion.Server.Auth;
using Bastion.Server.Data;
using Bastion.Server.OwnPackages;
using Bastion.Server.OwnPackages.Storage;
using Bastion.Server.Patching;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Upkeep;

/// <summary>Ein Speicherort für Sicherungen in der Liste.</summary>
/// <param name="Mounted">Bei Ordnern im Container: Sind sie eingebunden?</param>
public sealed record BackupStoreRow(BackupStoreEntity Store, StoreSettings Settings, int Copies, long Bytes, bool Mounted);

/// <summary>Automatische Sicherung einrichten: Zeitplan, Kennwort, Alarm und Speicherorte (ab 0.108.0).</summary>
public sealed class BackupStoreService(BastionDbContext db, BackupCopies copies, BackupPlans plans, UpkeepFolders folders, AuditLog audit, TimeProvider time, ILogger<BackupStoreService> logger)
{
    public const int Max = 2;
    private const string Gone = "Diesen Speicherort gibt es nicht mehr.";

    // ---------- Speicherorte ----------

    public async Task<IReadOnlyList<BackupStoreRow>> ListAsync(CancellationToken ct)
    {
        var used = await db.BackupCopies.AsNoTracking().Where(c => c.State == BackupCopyEntity.Good).GroupBy(c => c.StoreId).Select(g => new { g.Key, Count = g.Count(), Bytes = g.Sum(c => c.Size) }).ToDictionaryAsync(g => g.Key, ct);
        return (await db.BackupStores.AsNoTracking().OrderBy(s => s.CreatedUtc).ToListAsync(ct)).ConvertAll(s =>
        {
            var settings = BackupCopies.SettingsOf(s);
            var u = used.GetValueOrDefault(s.Id);
            return new BackupStoreRow(s, settings, u?.Count ?? 0, u?.Bytes ?? 0, s.Kind is not (StoreKinds.Local or StoreKinds.Nfs) || FolderStorage.IsMounted(settings.Folder));
        });
    }

    /// <summary>Was an welchem Speicherort liegt, je Datei.</summary>
    public async Task<ILookup<string, (BackupCopyEntity Copy, string Store)>> CopiesAsync(CancellationToken ct)
        => (await db.BackupCopies.AsNoTracking().Join(db.BackupStores, c => c.StoreId, s => s.Id, (c, s) => new { Copy = c, s.Name, s.CreatedUtc }).OrderBy(x => x.CreatedUtc).ToListAsync(ct)).ToLookup(x => x.Copy.Name, x => (x.Copy, x.Name));

    /// <summary>Eingaben prüfen und mit den hinterlegten Zugangsdaten zusammenführen. Auch für die Ersteinrichtung, dort gibt es noch keinen Speicherort.</summary>
    public async Task<(string? Problem, BackupStoreEntity? Old, string Kind, StoreSettings Settings, StoreSecret Secret)> ReadAsync(StoreForm form, CancellationToken ct)
    {
        BackupStoreEntity? old = null;
        if (form.Id is { } id && (old = await db.BackupStores.FirstOrDefaultAsync(s => s.Id == id, ct)) is null) return (Gone, null, "", new(), StoreSecret.None);
        var kind = old?.Kind ?? form.Kind ?? "";
        var (problem, clean) = OwnStoreService.Clean(kind, form.Settings, folders.Data, BackupCopies.LocalFolder);
        if (problem is not null) return (problem, old, kind, clean, StoreSecret.None);
        (problem, clean, var secret) = OwnStoreService.Merge(kind, clean with { Direct = false }, form.Secret, old is null ? null : BackupCopies.SettingsOf(old), () => copies.SecretOf(old!));
        return (problem, old, kind, clean, secret);
    }

    /// <summary>Speicherort zum Einspielen: ein eingerichteter, dann reicht seine Id, oder die Angaben aus dem Formular.</summary>
    public async Task<(string? Problem, string Kind, StoreSettings Settings, StoreSecret Secret)> SourceAsync(StoreForm form, CancellationToken ct)
    {
        try
        {
            if (form.Id is { } id) return await db.BackupStores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) is { } store ? (null, store.Kind, BackupCopies.SettingsOf(store), copies.SecretOf(store)) : (Gone, "", new(), StoreSecret.None);
            var (problem, _, kind, settings, secret) = await ReadAsync(form, ct);
            return (problem, kind, settings, secret);
        }
        catch (StoreException ex) { return (ex.Full, form.Kind ?? "", new(), StoreSecret.None); }
    }

    private Task<StoreTest> TryAsync(string kind, StoreSettings settings, StoreSecret secret, CancellationToken ct) => OwnStoreService.TryAsync("Sicherung", kind, settings, secret, null, logger, ct);

    /// <summary>Prüft Eingaben, ohne sie zu speichern.</summary>
    public async Task<StoreTest> TestAsync(StoreForm form, CancellationToken ct)
    {
        var (problem, _, kind, clean, secret) = await ReadAsync(form, ct);
        return problem is not null ? new(false, problem) : await TryAsync(kind, clean, secret, ct);
    }

    /// <summary>Prüft einen gespeicherten Ort und hält das Ergebnis fest.</summary>
    public async Task<StoreTest> TestAsync(Guid id, CancellationToken ct)
    {
        if (await db.BackupStores.FirstOrDefaultAsync(s => s.Id == id, ct) is not { } store) return new(false, Gone);
        StoreTest test;
        try { test = await TryAsync(store.Kind, BackupCopies.SettingsOf(store), copies.SecretOf(store), ct); }
        catch (StoreException ex) { test = new(false, ex.Message, ex.Help); }
        Note(store, test);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("system.backup.store.test", store.Name, store.Error ?? "Verbindung steht", ct);
        return test;
    }

    private void Note(BackupStoreEntity store, StoreTest test)
        => (store.TestedUtc, store.Error, store.FreeBytes) = (time.GetUtcNow(), test.Ok ? null : BackupCopies.Clip(test.Help is null ? test.Message : $"{test.Message} {test.Help}"), test.Free ?? store.FreeBytes);

    /// <summary>Speichert und prüft die Verbindung gleich mit. Steht sie nicht, ist der Ort trotzdem gespeichert.</summary>
    public async Task<(string? Problem, Guid? Id, StoreTest? Test)> SaveAsync(StoreForm form, CancellationToken ct)
    {
        var name = form.Name?.Trim() ?? "";
        if (name.Length is 0 or > 60 || name.Any(char.IsControl)) return ("Der Name braucht 1 bis 60 Zeichen.", null, null);
        var (problem, old, kind, clean, secret) = await ReadAsync(form, ct);
        if (problem is not null) return (problem, null, null);
        if (await db.BackupStores.AnyAsync(s => s.Name == name && (old == null || s.Id != old.Id), ct)) return ("Diesen Namen gibt es schon.", null, null);
        if (old is null && await db.BackupStores.CountAsync(ct) >= Max) return ($"Mehr als {Max} Speicherorte gehen nicht.", null, null);
        var before = old is null ? null : BackupCopies.SettingsOf(old);
        // Zweimal derselbe Ort schützt vor nichts.
        foreach (var other in await db.BackupStores.AsNoTracking().Where(s => old == null || s.Id != old.Id).ToListAsync(ct))
            if (other.Kind == kind && OwnStoreService.Place(BackupCopies.SettingsOf(other), kind) == OwnStoreService.Place(clean, kind)) return ($"Das ist derselbe Ort wie „{other.Name}“. Nimm für den zweiten einen anderen.", null, null);

        var test = await TryAsync(kind, clean, secret, ct);
        if (test is { Ok: true, Fingerprint: { } seen }) clean = clean with { Fingerprint = seen };
        var moved = old is not null && OwnStoreService.Place(before!, kind) != OwnStoreService.Place(clean, kind);
        var store = old ?? new BackupStoreEntity { Id = Guid.CreateVersion7(), Kind = kind, CreatedUtc = time.GetUtcNow() };
        var changes = old is null ? [clean.Text(kind)] : new[]
        {
            old.Name != name ? $"Name: {old.Name} → {name}" : null,
            before!.Text(kind) != clean.Text(kind) ? $"Ort: {before.Text(kind)} → {clean.Text(kind)}" : null,
            before.User != clean.User ? "Benutzer geändert" : null,
            form.Secret.Empty ? null : "Zugangsdaten erneuert",
            before.Fingerprint is { Length: > 0 } && before.Fingerprint != clean.Fingerprint ? "neuer Fingerabdruck erlaubt" : null,
        }.OfType<string>().ToArray();
        (store.Name, store.SettingsJson, store.Secret) = (name, JsonSerializer.Serialize(clean, JsonSerializerOptions.Web), copies.Protect(secret));
        Note(store, test);
        if (old is null) db.BackupStores.Add(store);
        // Am neuen Ort liegt noch nichts. Was am alten liegt, bleibt dort, Bastion kümmert sich aber nicht mehr darum.
        if (moved) await db.BackupCopies.Where(c => c.StoreId == store.Id).ExecuteDeleteAsync(ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(old is null ? "system.backup.store.create" : "system.backup.store.edit", name, $"{StoreKinds.Label(kind)}{(changes.Length > 0 ? ", " + string.Join(", ", changes) : "")}", ct);
        logger.LogInformation("Speicherort für Sicherungen „{Name}“ ({Kind}) gespeichert, Verbindung: {State}", AuditLog.OneLine(name), StoreKinds.Label(kind), test.Ok ? "steht" : test.Message);
        return (null, store.Id, test);
    }

    /// <summary>Entfernt den Speicherort aus Bastion. Die Sicherungen dort bleiben liegen.</summary>
    public async Task<string?> DeleteAsync(Guid id, CancellationToken ct)
    {
        if (await db.BackupStores.FirstOrDefaultAsync(s => s.Id == id, ct) is not { } store) return Gone;
        db.Remove(store);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("system.backup.store.delete", store.Name, $"{StoreKinds.Label(store.Kind)}, die Sicherungen dort bleiben liegen", ct);
        logger.LogInformation("Speicherort für Sicherungen „{Name}“ entfernt", store.Name);
        return null;
    }

    // ---------- Zeitplan, Aufräumen und Alarm ----------

    public async Task<string?> PlanAsync(BackupPlan plan, CancellationToken ct)
    {
        var old = plans.Plan;
        plan = plan with { Times = [.. plan.Times.Distinct().Order()] };
        if (plan.Problem() is { } problem) return problem;
        var now = time.GetUtcNow();
        if (plan.Text != old.Text || plan.Enabled && !old.Enabled) plan = plan with { SinceUtc = now };
        if (plan.AlarmOld && !old.AlarmOld) plan = plan with { AlarmSinceUtc = now };
        static string On(bool on) => on ? "an" : "aus";
        var changes = new[]
        {
            old.Enabled != plan.Enabled ? $"Automatische Sicherung: {On(plan.Enabled)}" : null,
            old.Text != plan.Text ? $"Zeitplan: {old.Text} → {plan.Text}" : null,
            old.Cleanup != plan.Cleanup ? $"Alte Sicherungen löschen: {On(plan.Cleanup)}" : null,
            old.Keep != plan.Keep ? $"Behalten: {old.Keep} → {plan.Keep}" : null,
            old.AlarmFailed != plan.AlarmFailed ? $"Alarm bei einem Fehler: {On(plan.AlarmFailed)}" : null,
            old.AlarmOld != plan.AlarmOld ? $"Alarm bei zu alter Sicherung: {On(plan.AlarmOld)}" : null,
            old.OldDays != plan.OldDays ? $"Zu alt ab: {old.OldDays} → {plan.OldDays} Tage" : null,
        }.OfType<string>().ToList();
        if (changes.Count == 0) return null;
        await plans.SaveAsync(db, plan, ct);
        await audit.WriteAsync("system.backup.plan", null, string.Join(", ", changes), ct);
        logger.LogInformation("Automatische Sicherung geändert: {Changes}", string.Join(", ", changes));
        return null;
    }

    /// <summary>Hinterlegt das Kennwort verschlüsselt. Frühere Sicherungen behalten ihr altes.</summary>
    public async Task<string?> PasswordAsync(string? password, string? again, bool kept, CancellationToken ct)
    {
        if (Problem(password, again) is { } problem) return problem;
        if (!kept) return "Bestätige, dass du das Kennwort außerhalb von Bastion gespeichert hast.";
        await plans.SaveAsync(db, plans.Plan with { Password = plans.Seal(password!), PasswordUtc = time.GetUtcNow() }, ct);
        await audit.WriteAsync("system.backup.password", ct: ct);
        logger.LogInformation("Kennwort für die Sicherungen hinterlegt");
        return null;
    }

    public static string? Problem(string? password, string? again) => password != again ? "Die Kennwörter stimmen nicht überein." : (password ?? "").Length < PasswordPolicy.MinLength ? $"Das Kennwort braucht mindestens {PasswordPolicy.MinLength} Zeichen."
        : password!.Length > 200 ? "Das Kennwort ist zu lang, höchstens 200 Zeichen." : null;

    /// <summary>Nächster Termin, null = aus.</summary>
    public DateTimeOffset? Next() => plans.Plan is { Enabled: true } plan ? Timetable.Next(plan, TimeZoneInfo.Local, time.GetUtcNow(), null) : null;
}

/// <summary>Eine Sicherung in der Liste, auf dem Server, an Speicherorten oder beides.</summary>
/// <param name="Here">Liegt auf diesem Server.</param>
public sealed record BackupRow(string Name, long Size, DateTimeOffset CreatedUtc, string Version, string Reason, string? Problem, bool Here, IReadOnlyList<(BackupCopyEntity Copy, string Store)> Copies)
{
    public static async Task<IReadOnlyList<BackupRow>> ListAsync(BackupService backups, BackupStoreService stores, CancellationToken ct)
    {
        var copies = await stores.CopiesAsync(ct);
        var here = backups.List();
        var names = here.Select(b => b.Name).ToHashSet();
        // Nur noch am Speicherort: Dort lässt sie sich einspielen und löschen.
        var there = copies.Where(g => !names.Contains(g.Key) && g.Any(c => c.Copy.State == BackupCopyEntity.Good)).Select(g => { var c = g.First().Copy; return new BackupRow(c.Name, c.Size, c.CreatedUtc, c.Version, c.Reason, null, false, [.. g]); });
        return [.. here.Select(b => new BackupRow(b.Name, b.Size, b.CreatedUtc, b.Version, b.Reason, b.Problem, true, [.. copies[b.Name]])).Concat(there).OrderByDescending(b => b.CreatedUtc)];
    }
}
