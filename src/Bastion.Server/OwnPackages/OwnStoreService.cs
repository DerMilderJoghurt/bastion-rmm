using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.OwnPackages.Storage;
using Bastion.Server.Tls;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.OwnPackages;

/// <summary>Eingaben zu einem Speicherort, so wie sie im Formular stehen.</summary>
/// <param name="Id">null = ein neuer.</param>
/// <param name="Address">S3 und WebDAV: Adresse mit https://. SMB: die Freigabe, zum Beispiel \\nas\pakete.</param>
/// <param name="Secret">Leer = das Hinterlegte bleibt.</param>
public sealed record StoreForm(Guid? Id, string? Kind, string? Name, StoreSettings Settings, StoreSecret Secret);

/// <summary>Was ein Test ergeben hat.</summary>
/// <param name="Fingerprint">Bei einem unbekannten Zertifikat: sein Fingerabdruck. Bei SFTP: der gesehene Schlüssel des Servers.</param>
/// <param name="Trust">Der Admin kann den Fingerabdruck ausdrücklich erlauben.</param>
public sealed record StoreTest(bool Ok, string Message, string? Help = null, string? Fingerprint = null, bool Trust = false, long? Free = null);

/// <summary>Ein Speicherort in der Liste.</summary>
public sealed record StoreRow(OwnStoreEntity Store, StoreSettings Settings, int Packages, int Files, long Bytes, bool Mounted, bool Locked);

/// <summary>Speicherorte anlegen, ändern, testen, löschen und Pakete umziehen (ab 0.101.0).</summary>
public sealed class OwnStoreService(BastionDbContext db, OwnFiles files, OwnSettings settings, TlsOptions tls, AuditLog audit, TimeProvider time, ILogger<OwnStoreService> logger)
{
    public const int Max = 20;
    public const string Gone = "Diesen Speicherort gibt es nicht mehr.";

    // ---------- Liste ----------

    public async Task<IReadOnlyList<StoreRow>> ListAsync(CancellationToken ct)
    {
        var stores = await db.OwnStores.AsNoTracking().OrderByDescending(s => s.Standard).ThenBy(s => s.Name).ToListAsync(ct);
        var known = await db.OwnFiles.AsNoTracking().Select(f => new { f.Sha256, f.Size, Store = f.StoreId ?? f.MoveTo }).ToListAsync(ct);
        var used = await (from f in db.OwnVersionFiles join v in db.OwnVersions on f.VersionId equals v.Id select new { f.Sha256, v.PackageId }).AsNoTracking().ToListAsync(ct);
        var packages = used.ToLookup(u => u.Sha256, u => u.PackageId);
        return stores.ConvertAll(s =>
        {
            var here = known.Where(f => f.Store == s.Id).ToList();
            var form = OwnFiles.SettingsOf(s);
            var there = s.Kind is StoreKinds.Local or StoreKinds.Nfs && FolderStorage.IsMounted(form.Folder);
            var locked = there && s.Kind == StoreKinds.Local && FolderStorage.IsLocked(form.Folder);
            return new StoreRow(s, form, here.SelectMany(f => packages[f.Sha256]).Distinct().Count(), here.Count, here.Sum(f => f.Size), s.Kind is not StoreKinds.Local and not StoreKinds.Nfs || there && !locked, locked);
        });
    }

    // ---------- Prüfen ----------

    /// <summary>Bringt die Eingaben in Form, was die Art nicht kennt, fällt weg.</summary>
    /// <returns>Meldung, wenn etwas fehlt, sonst null.</returns>
    /// <param name="local">Ordner im Container, den „Lokal“ meint. Pakete und Sicherungen haben je einen eigenen.</param>
    internal static (string? Problem, StoreSettings Settings) Clean(string kind, StoreSettings s, string dataFolder, string local = OwnFiles.DefaultFolder)
    {
        static string? T(string? text) => text?.Trim() is { Length: > 0 } t ? t : null;
        var (address, server, share, folder, user) = (T(s.Address), T(s.Server), T(s.Share), T(s.Folder), T(s.User));
        var print = T(s.Fingerprint);
        if (new[] { address, server, share, folder, user, T(s.Domain), T(s.Region), print }.Any(t => t is not null && (t.Length > 500 || t.Any(char.IsControl)))) return ("Eine Angabe ist zu lang oder enthält Steuerzeichen.", s);
        if (folder?.Split('/', '\\').Contains("..") == true) return ("Der Ordner darf kein „..“ enthalten.", s);
        switch (kind)
        {
            case StoreKinds.Local: return (null, new(Folder: local));
            case StoreKinds.Nfs:
                folder = folder?.TrimEnd('/');
                if (folder is null or { Length: < 2 } || folder[0] != '/') return ("Trag den Ordner im Container ein, zum Beispiel /speicher/nfs.", s);
                // Sonst landeten Pakete zwischen den Daten von Bastion oder des Systems.
                if (new[] { dataFolder, "/certs", "/proc", "/sys", "/dev", "/etc", "/app", OwnFiles.DefaultFolder }.Any(f => (folder + "/").StartsWith(f.TrimEnd('/') + "/", StringComparison.Ordinal)))
                    return ("Dieser Ordner gehört schon zu Bastion. Nimm einen eigenen, zum Beispiel /speicher/nfs.", s);
                return (null, new(Folder: folder));
            case StoreKinds.S3:
                if (address is not null && (!Uri.TryCreate(address, UriKind.Absolute, out var s3) || s3.Scheme is not ("https" or "http"))) return ("Die Adresse muss mit https:// anfangen.", s);
                if (share is null) return ("Trag den Bucket ein.", s);
                if (address is null && T(s.Region) is null) return ("Trag die Region ein, zum Beispiel eu-central-1.", s);
                if (user is null) return ("Trag den Access-Key ein.", s);
                return (null, new(address?.TrimEnd('/'), Share: share, Folder: folder?.Trim('/'), User: user, Region: T(s.Region) ?? "us-east-1", Direct: s.Direct, Fingerprint: print));
            case StoreKinds.WebDav:
                if (!Uri.TryCreate(address, UriKind.Absolute, out var dav) || dav.Scheme != "https") return ("Die Adresse muss mit https:// anfangen, sonst ginge das Kennwort unverschlüsselt durchs Netz.", s);
                if (dav.UserInfo.Length > 0) return ("Trag Benutzer und Kennwort in die Felder darunter ein, nicht in die Adresse.", s);
                return (null, new(address!.TrimEnd('/'), Folder: folder?.Trim('/'), User: user, Fingerprint: print));
            case StoreKinds.Smb:
                // \\server\freigabe\ordner in einem Feld, so wie man es aus dem Explorer kopiert.
                if (address is not null)
                {
                    var parts = address.Replace('/', '\\').Replace("smb:", "", StringComparison.OrdinalIgnoreCase).Split('\\', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (parts.Length < 2) return (@"Trag die Freigabe so ein: \\server\freigabe", s);
                    (server, share, folder) = (parts[0], parts[1], string.Join('/', [.. parts[2..], .. folder is null ? Array.Empty<string>() : [folder]]) is { Length: > 0 } f ? f : null);
                }
                if (server is null || share is null) return (@"Trag die Freigabe so ein: \\server\freigabe", s);
                if (user is null) return ("Trag den Benutzer ein.", s);
                return (null, new(Server: server, Share: share, Folder: folder?.Replace('\\', '/').Trim('/') is { Length: > 0 } inner ? inner : null, User: user, Domain: T(s.Domain), Port: s.Port == 445 ? null : s.Port));
            case StoreKinds.Sftp or StoreKinds.Ftps:
                if (server is null || Uri.CheckHostName(server) == UriHostNameType.Unknown) return ("Trag den Server ein, nur Name oder IP-Adresse.", s);
                if (s.Port is < 1 or > 65535) return ("Der Port muss zwischen 1 und 65535 liegen.", s);
                if (user is null) return ("Trag den Benutzer ein.", s);
                return (null, new(Server: server, Port: s.Port ?? StoreSettings.DefaultPort(kind, s.Implicit), Folder: folder ?? "/", User: user, ByKey: kind == StoreKinds.Sftp && s.ByKey, Implicit: kind == StoreKinds.Ftps && s.Implicit, Fingerprint: print));
            default: return ("Diese Art von Speicherort gibt es nicht.", s);
        }
    }

    /// <summary>Eingaben prüfen und mit den hinterlegten Zugangsdaten zusammenführen.</summary>
    private async Task<(string? Problem, OwnStoreEntity? Old, string Kind, StoreSettings Settings, StoreSecret Secret)> ReadAsync(StoreForm form, CancellationToken ct)
    {
        OwnStoreEntity? old = null;
        if (form.Id is { } id && (old = await db.OwnStores.FirstOrDefaultAsync(s => s.Id == id, ct)) is null) return (Gone, null, "", new(), StoreSecret.None);
        var kind = old?.Kind ?? form.Kind ?? "";
        var (problem, clean) = Clean(kind, form.Settings, tls.DataDirectory);
        if (problem is not null) return (problem, old, kind, clean, StoreSecret.None);
        (problem, clean, var secret) = Merge(kind, clean, form.Secret, old is null ? null : OwnFiles.SettingsOf(old), () => files.SecretOf(old!));
        return (problem, old, kind, clean, secret);
    }

    /// <summary>Führt geprüfte Eingaben mit den hinterlegten Zugangsdaten zusammen. Gilt für Pakete und für Sicherungen.</summary>
    /// <param name="before">Bisherige Einstellungen, null = ein neuer Ort.</param>
    internal static (string? Problem, StoreSettings Settings, StoreSecret Secret) Merge(string kind, StoreSettings clean, StoreSecret entered, StoreSettings? before, Func<StoreSecret> stored)
    {
        if (kind is StoreKinds.Local or StoreKinds.Nfs) return (null, clean, StoreSecret.None);
        var given = clean.ByKey ? new StoreSecret(Key: entered.Key?.Trim(), Passphrase: entered.Passphrase) : new StoreSecret(entered.Password);
        if (before is null) return (given.Empty ? Missing(kind, clean) : null, clean, given);
        var moved = before.Target(kind) != clean.Target(kind);
        // Der gemerkte Fingerabdruck gehört zum alten Server.
        if (moved && clean.Fingerprint == before.Fingerprint) clean = clean with { Fingerprint = null };
        if (!given.Empty) return (null, clean, given);
        if (moved) return ("Die Adresse ist neu. Gib deshalb die Zugangsdaten noch einmal ein, sonst gingen die alten an einen anderen Server.", clean, given);
        StoreSecret kept;
        try { kept = stored(); }
        catch (StoreException ex) { return (ex.Full, clean, given); }
        return ((clean.ByKey ? kept.Key : kept.Password) is null or "" ? Missing(kind, clean) : null, clean, kept);
    }

    private static string Missing(string kind, StoreSettings s) => kind == StoreKinds.S3 ? "Trag den Secret-Key ein." : s.ByKey ? "Trag den privaten Schlüssel ein." : "Trag das Kennwort ein.";

    // ---------- Testen ----------

    private Task<StoreTest> TryAsync(string kind, StoreSettings settings, StoreSecret secret, CancellationToken ct) => TryAsync("Paketspeicher", kind, settings, secret, files.Fallback, logger, ct);

    /// <param name="area">So heißt es im Log, „Paketspeicher“ oder „Sicherung“.</param>
    internal static async Task<StoreTest> TryAsync(string area, string kind, StoreSettings settings, StoreSecret secret, string? fallback, ILogger logger, CancellationToken ct)
    {
        try
        {
            using var storage = PackageStorage.Create(kind, settings, secret, fallback);
            await storage.TestAsync(ct);
            return new(true, kind is StoreKinds.Nfs || storage is FolderStorage { Mounted: true } ? "Ordner gefunden." : kind == StoreKinds.Local ? "Der Datenordner ist beschreibbar." : "Verbindung steht.",
                Fingerprint: storage.SeenFingerprint, Free: await storage.FreeAsync(ct));
        }
        catch (StoreException ex)
        {
            logger.LogWarning("{Area}, Test von {Kind} an {Place}: {Message} ({Cause})", area, StoreKinds.Label(kind), AuditLog.OneLine(settings.Text(kind)), AuditLog.OneLine(ex.Message), AuditLog.OneLine(ex.InnerException?.Message ?? "keine weiteren Angaben"));
            return new(false, ex.Message, ex.Help, ex.Fingerprint, ex.Fingerprint is not null);
        }
    }

    /// <summary>Prüft Eingaben, ohne sie zu speichern.</summary>
    public async Task<StoreTest> TestAsync(StoreForm form, CancellationToken ct)
    {
        var (problem, _, kind, clean, secret) = await ReadAsync(form, ct);
        return problem is not null ? new(false, problem) : await TryAsync(kind, clean, secret, ct);
    }

    /// <summary>Prüft einen gespeicherten Ort und hält das Ergebnis fest.</summary>
    public async Task<StoreTest> TestAsync(Guid id, CancellationToken ct)
    {
        if (await db.OwnStores.FirstOrDefaultAsync(s => s.Id == id, ct) is not { } store) return new(false, Gone);
        await files.TestAsync(db, store, ct);
        await audit.WriteAsync("package.store.test", store.Name, store.Error ?? "Verbindung steht", ct);
        return store.Error is { } error ? new(false, error) : new(true, store.Kind is StoreKinds.Local or StoreKinds.Nfs ? "Der Ordner ist beschreibbar." : "Verbindung steht.", Free: store.FreeBytes);
    }

    // ---------- Speichern ----------

    /// <summary>Speichert und prüft die Verbindung gleich mit. Steht sie nicht, ist der Ort trotzdem gespeichert.</summary>
    public async Task<(string? Problem, Guid? Id, StoreTest? Test)> SaveAsync(StoreForm form, CancellationToken ct)
    {
        var name = form.Name?.Trim() ?? "";
        if (name.Length is 0 or > 60) return ("Der Name braucht 1 bis 60 Zeichen.", null, null);
        var (problem, old, kind, clean, secret) = await ReadAsync(form, ct);
        if (problem is not null) return (problem, null, null);
        if (await db.OwnStores.AnyAsync(s => s.Name == name && (old == null || s.Id != old.Id), ct)) return ("Diesen Namen gibt es schon.", null, null);
        if (old is null && kind == StoreKinds.Local && await db.OwnStores.AnyAsync(s => s.Kind == StoreKinds.Local, ct)) return ("Den lokalen Speicher gibt es schon.", null, null);
        if (old is null && await db.OwnStores.CountAsync(ct) >= Max) return ($"Mehr als {Max} Speicherorte gehen nicht.", null, null);

        var before = old is null ? null : OwnFiles.SettingsOf(old);
        var test = await TryAsync(kind, clean, secret, ct);
        if (test is { Ok: true, Fingerprint: { } seen }) clean = clean with { Fingerprint = seen };
        if (old is not null && Place(before!, kind) != Place(clean, kind) && await MissingThereAsync(old, kind, clean, secret, ct) is { } lost) return (lost, null, null);

        var store = old ?? new OwnStoreEntity { Id = Guid.CreateVersion7(), Kind = kind, CreatedUtc = time.GetUtcNow() };
        var changes = old is null ? [clean.Text(kind)] : new[]
        {
            old.Name != name ? $"Name: {old.Name} → {name}" : null,
            before!.Text(kind) != clean.Text(kind) ? $"Ort: {before.Text(kind)} → {clean.Text(kind)}" : null,
            before.User != clean.User ? "Benutzer geändert" : null,
            form.Secret.Empty ? null : "Zugangsdaten erneuert",
            before.Direct != clean.Direct ? $"Geräte laden direkt vom Speicher: {(clean.Direct ? "ein" : "aus")}" : null,
            before.Fingerprint is { Length: > 0 } && before.Fingerprint != clean.Fingerprint ? "neuer Fingerabdruck erlaubt" : null,
        }.OfType<string>().ToArray();
        (store.Name, store.SettingsJson, store.Secret) = (name, JsonSerializer.Serialize(clean, JsonSerializerOptions.Web), files.Protect(secret));
        (store.TestedUtc, store.Error, store.FreeBytes) = (time.GetUtcNow(), test.Ok ? null : test.Help is null ? test.Message : $"{test.Message} {test.Help}", test.Free);
        if (old is null) db.OwnStores.Add(store);
        // Nach einer Änderung lohnt sich ein neuer Versuch sofort.
        foreach (var f in await db.OwnFiles.Where(f => f.Tries > 0 && (f.MoveTo == store.Id || f.StoreId == store.Id)).ToListAsync(ct)) (f.Tries, f.TriedUtc, f.Error) = (0, null, null);
        await db.SaveChangesAsync(ct);
        files.Wake();
        await audit.WriteAsync(old is null ? "package.store.create" : "package.store.edit", name, $"{StoreKinds.Label(kind)}{(changes.Length > 0 ? ", " + string.Join(", ", changes) : "")}", ct);
        logger.LogInformation("Paketspeicher „{Name}“ ({Kind}) gespeichert, Verbindung: {State}", AuditLog.OneLine(name), StoreKinds.Label(kind), test.Ok ? "steht" : test.Message);
        return (null, store.Id, test);
    }

    /// <summary>Wo die Dateien liegen, ohne Benutzer und Kennwort.</summary>
    internal static string Place(StoreSettings s, string kind) => $"{s.Target(kind)}|{s.Share}|{s.Folder?.Trim('/')}|{(kind == StoreKinds.WebDav ? s.Address : null)}";

    /// <summary>Liegen hier schon Pakete, müssen sie auch unter der neuen Angabe zu finden sein, etwa wenn nur der Server einen neuen Namen hat.</summary>
    private async Task<string?> MissingThereAsync(OwnStoreEntity old, string kind, StoreSettings settings, StoreSecret secret, CancellationToken ct)
    {
        var sample = await db.OwnFiles.AsNoTracking().Where(f => f.StoreId == old.Id).OrderByDescending(f => f.CreatedUtc).Take(5).ToListAsync(ct);
        if (sample.Count == 0) return null;
        try
        {
            using var storage = PackageStorage.Create(kind, settings, secret, files.Fallback);
            foreach (var f in sample)
                if (await storage.SizeAsync(f.Sha256, ct) != f.Size) return "Dort liegen die Pakete aus diesem Speicherort nicht. Leg für den neuen Ort einen eigenen Speicherort an und zieh die Pakete um.";
            return null;
        }
        catch (StoreException ex) { return "Hier liegen schon Pakete, deshalb muss die neue Angabe erreichbar sein. " + ex.Full; }
    }

    public async Task<string?> StandardAsync(Guid id, CancellationToken ct)
    {
        if (await db.OwnStores.FirstOrDefaultAsync(s => s.Id == id, ct) is not { } store) return Gone;
        if (store.Standard) return null;
        // Die Datenbank lässt nur einen Standard zu und prüft das nach jeder Zeile. Der alte muss deshalb zuerst weg.
        await using (var both = await db.Database.BeginTransactionAsync(ct))
        {
            await db.OwnStores.Where(s => s.Standard).ExecuteUpdateAsync(s => s.SetProperty(x => x.Standard, false), ct);
            store.Standard = true;
            await db.SaveChangesAsync(ct);
            await both.CommitAsync(ct);
        }
        await audit.WriteAsync("package.store.standard", store.Name, "Neue Pakete landen jetzt hier", ct);
        logger.LogInformation("Paketspeicher: „{Name}“ ist jetzt der Standard", store.Name);
        return null;
    }

    public async Task<string?> DeleteAsync(Guid id, CancellationToken ct)
    {
        if (await db.OwnStores.FirstOrDefaultAsync(s => s.Id == id, ct) is not { } store) return Gone;
        if (store.Standard) return $"„{store.Name}“ ist der Standard. Setz zuerst einen anderen Speicherort als Standard.";
        if (await db.OwnFiles.AnyAsync(f => f.StoreId == id || f.MoveTo == id, ct)) return $"In „{store.Name}“ liegen noch Pakete. Zieh sie zuerst um oder lösche sie.";
        db.Remove(store);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("package.store.delete", store.Name, $"{StoreKinds.Label(store.Kind)}, am Speicherort selbst ist nichts gelöscht", ct);
        logger.LogInformation("Paketspeicher „{Name}“ gelöscht", store.Name);
        return null;
    }

    // ---------- Umziehen ----------

    /// <summary>Datei eines Pakets für das Fenster „Pakete umziehen“.</summary>
    public sealed record MoveFile(Guid? Store, Guid? To, long Size, int? Percent, string? Error);
    public sealed record MovePackage(Guid Id, string Name, int Versions, IReadOnlyList<MoveFile> Files);

    public async Task<IReadOnlyList<MovePackage>> PackagesAsync(CancellationToken ct)
    {
        var known = await db.OwnFiles.AsNoTracking().ToDictionaryAsync(f => f.Sha256, ct);
        var rows = await db.OwnPackages.AsNoTracking().Include(p => p.Versions).ThenInclude(v => v.Files).OrderBy(p => p.Name).ToListAsync(ct);
        return rows.ConvertAll(p => new MovePackage(p.Id, p.Name, p.Versions.Count, [.. p.Versions.SelectMany(v => v.Files).Select(f => f.Sha256).Distinct().Select(known.GetValueOrDefault).OfType<OwnFileEntity>()
            .Select(f => new MoveFile(f.StoreId, f.MoveTo, f.Size, f.MoveTo is null ? null : files.PercentOf(f.Sha256), f.Error))]));
    }

    /// <summary>Merkt Dateien zum Umziehen vor, den Rest macht der Hintergrund.</summary>
    /// <param name="only">Nur diese Pakete, leer = alle.</param>
    public async Task<(string? Problem, int Count)> MoveAsync(Guid from, Guid to, IReadOnlyCollection<Guid>? only, CancellationToken ct)
    {
        if (from == to) return ("Wähl zwei verschiedene Speicherorte.", 0);
        var stores = await db.OwnStores.AsNoTracking().Where(s => s.Id == from || s.Id == to).ToDictionaryAsync(s => s.Id, ct);
        if (stores.Count < 2) return (Gone, 0);
        var shas = only is { Count: > 0 } ? await (from f in db.OwnVersionFiles join v in db.OwnVersions on f.VersionId equals v.Id where only.Contains(v.PackageId) select f.Sha256).Distinct().ToListAsync(ct) : null;
        var list = await db.OwnFiles.Where(f => (f.StoreId == from || f.StoreId == null && f.MoveTo == from) && f.MoveTo != to).ToListAsync(ct);
        if (shas is not null) list = [.. list.Where(f => shas.Contains(f.Sha256))];
        if (list.Count == 0) return ("Dort liegt nichts mehr, was umziehen könnte.", 0);
        if (stores[to].Kind == StoreKinds.Local && await files.RoomAsync(db, list.Sum(f => f.Size), to, ct) is { } full) return (full, 0);
        foreach (var f in list) (f.MoveTo, f.Tries, f.TriedUtc, f.Error) = (to, 0, null, null);
        await db.SaveChangesAsync(ct);
        files.Wake();
        await audit.WriteAsync("package.store.move", stores[to].Name, $"{(list.Count == 1 ? "1 Datei" : $"{list.Count} Dateien")} mit {OwnFiles.Size(list.Sum(f => f.Size))} von „{stores[from].Name}“", ct);
        logger.LogInformation("Paketspeicher: {Count} Dateien mit {Size} ziehen von „{From}“ nach „{To}“ um", list.Count, OwnFiles.Size(list.Sum(f => f.Size)), stores[from].Name, stores[to].Name);
        return (null, list.Count);
    }

    /// <summary>Hält den Umzug an. Die Datei, die gerade kopiert wird, geht noch zu Ende, alles andere bleibt, wo es ist.</summary>
    public async Task<int> StopAsync(CancellationToken ct)
    {
        var waiting = await db.OwnFiles.Where(f => f.StoreId != null && f.MoveTo != null).ToListAsync(ct);
        foreach (var f in waiting) (f.MoveTo, f.Tries, f.TriedUtc, f.Error) = (null, 0, null, null);
        if (waiting.Count == 0) return 0;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("package.store.stop", null, waiting.Count == 1 ? "1 Datei bleibt, wo sie ist" : $"{waiting.Count} Dateien bleiben, wo sie sind", ct);
        logger.LogInformation("Paketspeicher: Umzug angehalten, {Count} Dateien bleiben, wo sie sind", waiting.Count);
        return waiting.Count;
    }

    // ---------- Grenzen ----------

    public async Task<string?> LimitsAsync(OwnLimits limits, CancellationToken ct)
    {
        if (limits.Problem() is { } problem) return problem;
        var old = settings.Limits;
        static string Gb(int n, string zero) => n == 0 ? zero : $"{n} GB";
        var changes = new[]
        {
            old.MaxFile != limits.MaxFile ? $"Größte Datei: {old.MaxFile} GB → {limits.MaxFile} GB" : null,
            old.LocalMax != limits.LocalMax ? $"Platz im lokalen Speicher: {Gb(old.LocalMax, "unbegrenzt")} → {Gb(limits.LocalMax, "unbegrenzt")}" : null,
            old.KeepFree != limits.KeepFree ? $"Freier Platz: {old.KeepFree} GB → {limits.KeepFree} GB" : null,
            old.KeepDays != limits.KeepDays ? $"Alte Versionen löschen: {Days(old.KeepDays)} → {Days(limits.KeepDays)}" : null,
            old.KeepVersions != limits.KeepVersions ? $"Letzte Versionen behalten: {old.KeepVersions} → {limits.KeepVersions}" : null,
            old.Downloads != limits.Downloads ? $"Gleichzeitige Downloads: {Count(old.Downloads)} → {Count(limits.Downloads)}" : null,
            old.Cache != limits.Cache ? $"Zwischenspeicher: {Gb(old.Cache, "aus")} → {Gb(limits.Cache, "aus")}" : null,
        }.OfType<string>().ToList();
        if (changes.Count == 0) return null;
        await settings.SaveAsync(db, limits, ct);
        files.Wake();
        await audit.WriteAsync("package.store.limits", null, string.Join(", ", changes), ct);
        logger.LogInformation("Paketspeicher, Grenzen geändert: {Changes}", string.Join(", ", changes));
        return null;
        static string Days(int n) => n == 0 ? "nie" : $"nach {n} Tagen";
        static string Count(int n) => n == 0 ? "unbegrenzt" : n.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
