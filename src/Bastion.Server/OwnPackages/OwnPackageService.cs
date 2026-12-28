using Bastion.Server.CustomFields;
using Bastion.Server.Data;
using Bastion.Server.Packages;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.OwnPackages;

/// <summary>Angaben aus dem Fenster „Neues Paket“.</summary>
/// <param name="Package">Paket, das es schon gibt. null = ein neues.</param>
/// <param name="VersionId">Version, die geändert wird. null = eine neue.</param>
/// <param name="Upload">Hochgeladenes Installationsprogramm. null = beim Ändern bleibt es, wie es ist.</param>
/// <param name="Extras">Zusatzdateien in ihrer Reihenfolge: Kennung eines Uploads oder Prüfsumme einer Datei, die schon dabei ist. null = beim Ändern bleiben sie.</param>
/// <param name="OkCodes">Weitere Codes für „erfolgreich“, mit Komma getrennt.</param>
/// <param name="RebootCodes">Weitere Codes für „Neustart nötig“.</param>
public sealed record OwnInput(Guid? Package, Guid? VersionId, Guid? Upload, IReadOnlyList<string>? Extras, string? Name, string? Version, string? Description, string? Kind, string? InstalledAs, string? InstallArgs, string? UninstallArgs, Guid? Customer, Guid? Store,
    int? Timeout, string? OkCodes, string? RebootCodes, bool Unlisted);

/// <summary>Vorschau der fertigen Zeile für ein Gerät.</summary>
/// <param name="Problem">null = so kann das Gerät das Paket installieren.</param>
/// <param name="Missing">Felder ohne Wert.</param>
/// <param name="Sources">Je Platzhalter, woher der Wert kommt.</param>
public sealed record OwnPreview(string Program, IReadOnlyList<OwnArgPart> Parts, IReadOnlyList<string> Missing, string? Problem, IReadOnlyList<OwnSource> Sources);
/// <param name="Scope">device, site, customer oder default, null = kein Wert.</param>
/// <param name="Label">Name des Felds, null = dieses Feld gibt es nicht.</param>
public sealed record OwnSource(string Name, string? Label, string? Scope, string? Where, bool Secret, IReadOnlyList<string> Targets);

/// <summary>Eigene Pakete anlegen, ändern, testen, freigeben und löschen (ab 0.101.0). Verteilt werden sie von <see cref="PackageService"/>.</summary>
public sealed class OwnPackageService(BastionDbContext db, OwnOrders orders, OwnFiles files, OwnUploads uploads, OwnSettings settings, PackageService packages, IDataProtectionProvider protection, AuditLog audit, TimeProvider time, ILogger<OwnPackageService> logger)
{
    private static string? Trimmed(string? s) => string.IsNullOrWhiteSpace(s) ? null : CleanText.Of(s.Trim());

    // ---------- Speichern ----------

    /// <param name="user">Anmeldename, ihm gehören die Uploads.</param>
    /// <param name="by">Name für die Anzeige.</param>
    /// <returns>Fehlertext oder das Paket und die Version.</returns>
    public async Task<(string? Problem, OwnPackageEntity? Package, OwnVersionEntity? Version)> SaveAsync(OwnInput input, string user, string by, CancellationToken ct)
    {
        static (string?, OwnPackageEntity?, OwnVersionEntity?) No(string why) => (why, null, null);
        var (name, number, installedAs) = (Trimmed(input.Name), Trimmed(input.Version), Trimmed(input.InstalledAs));
        var (install, uninstall) = (input.InstallArgs?.Trim() ?? "", input.UninstallArgs?.Trim() ?? "");
        if (OwnPackageRules.NameProblem(name) is { } a) return No(a);
        if (OwnPackageRules.VersionProblem(number) is { } b) return No(b);
        if (OwnPackageRules.InstalledAsProblem(installedAs) is { } c) return No(c);
        if (OwnPlaceholders.Problem(install) is { } d) return No($"Installation: {d}");
        if (OwnPlaceholders.Problem(uninstall) is { } e) return No($"Deinstallation: {e}");
        if (Trimmed(input.Description) is { Length: > OwnPackageRules.MaxDescription }) return No($"Die Beschreibung darf höchstens {OwnPackageRules.MaxDescription} Zeichen haben.");
        if (input.Timeout is < 1 or > OwnPackageRules.MaxTimeout) return No($"Die Zeitgrenze muss zwischen 1 und {OwnPackageRules.MaxTimeout} Minuten liegen.");
        if (OwnPackageRules.Numbers(input.OkCodes) is not { } ok || OwnPackageRules.Numbers(input.RebootCodes) is not { } reboot) return No("Codes sind Zahlen, mit Komma getrennt.");
        if (ok.Count + reboot.Count > OwnPackageRules.MaxCodes || ok.Intersect(reboot).Any()) return No("Ein Code kann nur eine Bedeutung haben, und es gehen höchstens 20.");
        if (input.Customer is { } customer && !await db.Customers.AnyAsync(x => x.Id == customer, ct)) return No("Diesen Kunden gibt es nicht mehr.");

        var now = time.GetUtcNow();
        var package = input.Package is { } id ? await db.OwnPackages.Include(p => p.Versions).ThenInclude(v => v.Files).FirstOrDefaultAsync(p => p.Id == id, ct) : null;
        if (input.Package is not null && package is null) return No("Dieses Paket gibt es nicht mehr.");
        if (package is null && await db.OwnPackages.AnyAsync(p => p.Name.ToLower() == name!.ToLower() && p.CustomerId == input.Customer, ct)) return No($"„{name}“ gibt es schon. Lade die Datei dort als neue Version hoch.");
        var version = input.VersionId is { } vid ? package?.Versions.Find(v => v.Id == vid) : null;
        if (input.VersionId is not null && version is null) return No("Diese Version gibt es nicht mehr.");
        if (package?.Versions.Find(v => v != version && ProgramVersion.Same(v.Version, number)) is not null) return No($"Die Version {number} gibt es bei diesem Paket schon.");
        if (version is null && package?.Versions.Count >= OwnPackageRules.MaxVersions) return No($"Ein Paket fasst höchstens {OwnPackageRules.MaxVersions} Versionen.");

        // Dateien: das Installationsprogramm und bis zu 20 weitere.
        OwnUpload? main = null;
        if (input.Upload is { } up)
        {
            main = uploads.Find(up, user);
            if (main?.Sha256 is null) return No("Die Installationsdatei ist nicht mehr da. Bitte noch einmal hochladen.");
            if (uploads.Read(main) is null) return No("Das ist kein Installationsprogramm für Windows. Es gehen MSI- und EXE-Dateien.");
        }
        else if (version is null) return No("Bitte zuerst eine MSI- oder EXE-Datei auswählen.");
        var kind = InstallerKinds.Find(input.Kind)?.Key ?? main?.Facts?.Kind ?? version?.Kind ?? InstallerKinds.Unknown;
        // Die Endung entscheidet, womit die Datei startet: msiexec oder sie selbst.
        var firstName = main?.Name ?? version!.Files.OrderBy(f => f.Position).First().Name;
        if (kind == InstallerKinds.Msi != firstName.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)) return No(kind == InstallerKinds.Msi ? "„MSI“ passt nicht zu einer EXE-Datei. Nimm „MSI in EXE“." : "Zu einer MSI-Datei passt nur der Installer-Typ „MSI“.");
        List<(string Name, string Sha, OwnUpload? Upload)> all = [main is null ? (firstName, version!.Files.OrderBy(f => f.Position).First().Sha256, null) : (main.Name, main.Sha256!, main)];
        foreach (var x in input.Extras ?? [.. version?.Files.Where(f => f.Position > 0).OrderBy(f => f.Position).Select(f => f.Sha256) ?? []])
        {
            if (Guid.TryParse(x, out var extra) && uploads.Find(extra, user) is { Sha256: { } sha } u) all.Add((u.Name, sha, u));
            else if ((version?.Files ?? package?.Versions.SelectMany(v => v.Files))?.FirstOrDefault(f => f.Position > 0 && f.Sha256 == x) is { } kept) all.Add((kept.Name, kept.Sha256, null));
            else return No("Eine Zusatzdatei ist nicht mehr da. Bitte noch einmal hochladen.");
        }
        if (all.Count > OwnPackageRules.MaxExtra + 1) return No($"Es gehen höchstens {OwnPackageRules.MaxExtra} Zusatzdateien.");
        if (all.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice) return No($"„{twice.Key}“ ist doppelt dabei. Am Gerät liegen alle Dateien in einem Ordner.");

        var fresh = package is null;
        if (package is null)
        {
            package = new() { Id = Guid.CreateVersion7(), Slug = await SlugAsync(name!, ct), CreatedUtc = now, CreatedBy = by };
            db.OwnPackages.Add(package);
        }
        (package.Name, package.Description, package.CustomerId, package.InstalledAs, package.Unlisted, package.UpdatedUtc, package.UpdatedBy) = (name!, Trimmed(input.Description) ?? "", input.Customer, installedAs, input.Unlisted, now, by);
        (string Kind, string Install, string Uninstall, string Files)? before = version is null ? null : (version.Kind, orders.Unprotect(version.InstallArgs), orders.Unprotect(version.UninstallArgs), string.Join('|', version.Files.OrderBy(f => f.Position).Select(f => f.Name + f.Sha256)));
        var added = version is null;
        // Über die Liste am Paket hielte EF die neue Version wegen ihrer fertigen Kennung für eine vorhandene.
        if (version is null) db.OwnVersions.Add(version = new() { Id = Guid.CreateVersion7(), PackageId = package.Id, CreatedUtc = now, CreatedBy = by });
        (version.Version, version.Kind, version.TimeoutMinutes) = (number!, kind, input.Timeout ?? version.TimeoutMinutes);
        if (before?.Install != install || added) version.InstallArgs = orders.Protect(install);
        if (before?.Uninstall != uninstall || added) version.UninstallArgs = orders.Protect(uninstall);
        version.CodesJson = OwnPackageRules.ToJson([.. ok.Select(n => new OwnExitCode(n, OwnExitCode.Fine)), .. reboot.Select(n => new OwnExitCode(n, OwnExitCode.Reboot))]);
        if (main?.Facts is { } facts)
            (version.Mark, version.Publisher, version.Signer, version.Arch, version.ProductCode, version.UpgradeCode, version.Shown) = (Clip(facts.Mark, 200), Clip(facts.Publisher, 200), Clip(facts.Signer, 200), facts.Arch, facts.ProductCode, facts.UpgradeCode, facts.Kind == InstallerKinds.Msi ? Clip(facts.Version, 128) : null);
        foreach (var f in all.Where(f => f.Upload is not null).DistinctBy(f => f.Sha)) await files.AddAsync(db, f.Upload!.Path, f.Sha, f.Upload.Size, input.Store, ct);
        var names = string.Join('|', all.Select(f => f.Name + f.Sha));
        if (before?.Files != names)
        {
            if (!added) { db.OwnVersionFiles.RemoveRange(version.Files); await db.SaveChangesAsync(ct); }
            version.Files = [.. all.Select((f, i) => new OwnVersionFileEntity { VersionId = version.Id, Position = i, Name = f.Name, Sha256 = f.Sha })];
            db.OwnVersionFiles.AddRange(version.Files);
        }
        // Freigegeben war etwas anderes.
        var reopened = !added && version.ReleasedUtc is not null && before is { } old && (old.Kind != kind || old.Install != install || old.Uninstall != uninstall || old.Files != names);
        if (reopened) (version.ReleasedUtc, version.ReleasedBy) = (null, null);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation }) { return No("Jemand anderes hat gerade dasselbe gespeichert. Bitte die Seite neu laden."); }
        foreach (var f in all) if (f.Upload is { } done) uploads.Drop(done);
        files.Wake();
        await packages.SyncAsync(db, ct);
        var what = $"Version {version.Version}, {InstallerKinds.Label(version.Kind)}, {(all.Count == 1 ? "1 Datei" : $"{all.Count} Dateien")}{(package.CustomerId is null ? "" : ", nur für einen Kunden")}{(reopened ? ", braucht eine neue Freigabe" : "")}";
        await audit.WriteAsync(fresh ? "package.own.create" : added ? "package.own.version" : "package.own.edit", package.Name, what, ct);
        logger.LogInformation("Eigene Pakete: {By} hat „{Name}“ {What}: {Details}", by, AuditLog.OneLine(package.Name), fresh ? "angelegt" : added ? "um eine Version ergänzt" : "geändert", AuditLog.OneLine(what));
        return (null, package, version);
    }

    private static string? Clip(string? s, int max) => CleanText.Of(s) is not { Length: > 0 } clean ? null : clean.Length <= max ? clean : clean[..max];

    private async Task<string> SlugAsync(string name, CancellationToken ct)
    {
        var slug = OwnPackageRules.Slug(name);
        var taken = (await db.OwnPackages.Where(p => p.Slug.StartsWith(slug)).Select(p => p.Slug).ToListAsync(ct)).ToHashSet();
        if (!taken.Contains(slug)) return slug;
        for (var i = 2; ; i++) if (!taken.Contains($"{slug}-{i}")) return $"{slug}-{i}";
    }

    // ---------- Freigeben ----------

    /// <summary>Gibt eine Version frei oder nimmt die Freigabe zurück. Ein Testlauf davor ist freiwillig.</summary>
    public async Task<string?> ReleaseAsync(Guid id, bool release, string by, CancellationToken ct)
    {
        if (await db.OwnVersions.FirstOrDefaultAsync(v => v.Id == id, ct) is not { } version) return "Diese Version gibt es nicht mehr.";
        var package = await db.OwnPackages.AsNoTracking().FirstAsync(p => p.Id == version.PackageId, ct);
        if (release == version.ReleasedUtc is not null) return null;
        (version.ReleasedUtc, version.ReleasedBy) = (release ? time.GetUtcNow() : null, release ? by : null);
        await db.SaveChangesAsync(ct);
        await packages.SyncAsync(db, ct);
        var tested = version.TestJobId is { } job && await db.PackageJobs.AnyAsync(j => j.Id == job && (j.State == PackageJobEntity.Ok || j.State == PackageJobEntity.Reboot), ct);
        await audit.WriteAsync(release ? "package.own.release" : "package.own.withdraw", package.Name, $"Version {version.Version}{(release ? tested ? ", nach einem erfolgreichen Test" : ", ohne erfolgreichen Test" : "")}", ct);
        logger.LogInformation("Eigene Pakete: {By} hat „{Name}“ {Version} {What}", by, package.Name, version.Version, release ? tested ? "nach einem Test freigegeben" : "ohne Test freigegeben" : "zurückgezogen");
        return null;
    }

    /// <summary>Installiert eine Version auf einem Gerät, auch wenn sie noch nicht freigegeben ist.</summary>
    public async Task<(string? Problem, PackageJobEntity? Job)> TestAsync(Guid id, Guid device, string runAs, string by, CancellationToken ct)
    {
        if (await db.OwnVersions.FirstOrDefaultAsync(v => v.Id == id, ct) is not { } version) return ("Diese Version gibt es nicht mehr.", null);
        if (orders.Book.Items.FirstOrDefault(i => i.Id == version.PackageId) is not { } item) return ("Dieses Paket gibt es nicht mehr.", null);
        var stand = (await packages.StandsAsync(db, [device], ct))[device];
        if (stand.Own.Problem(new(item.Key, item.Name)) is { } problem && problem != PackageRules.Unreleased) return (PackageRules.Label(PackageRules.Skips, problem) + ".", null);
        var here = stand.Find(item.Key);
        var (jobs, already) = await packages.QueueAsync(db, [device], new(item.Key, item.Name, version.Version), here is null ? PackageRules.Install : PackageRules.Upgrade, OwnPackaging.Manager, runAs, by, ct, PackageRules.Test);
        if (already > 0 || jobs is not [var job]) return ("Auf diesem Gerät steht das Paket schon an.", null);
        job.FromVersion = here?.Version is { Length: > 0 and <= 128 } from ? from : null;
        version.TestJobId = job.Id;
        await db.SaveChangesAsync(ct);
        return (null, job);
    }

    // ---------- Löschen ----------

    /// <summary>Konfigurationen, die das Paket oder genau diese Version benutzen.</summary>
    public static IReadOnlyList<string> UsedBy(PackageBook book, string key, string? version = null)
        => [.. book.Configs.Where(c => c.Source == OwnPackaging.Manager && PackageRules.Packages(c).Exists(p => p.Id.Equals(key, StringComparison.OrdinalIgnoreCase) && (version is null || ProgramVersion.Same(p.Version, version)))).Select(c => c.Name)];

    public async Task<string?> DeleteAsync(Guid id, string by, CancellationToken ct)
    {
        if (await db.OwnPackages.FirstOrDefaultAsync(p => p.Id == id, ct) is not { } package) return null;
        if (UsedBy(packages.Book, OwnBook.KeyOf(package.Slug)) is { Count: > 0 } used) return $"„{package.Name}“ steckt noch in: {string.Join(", ", used.Select(u => $"„{u}“"))}. Nimm es dort zuerst heraus.";
        db.Remove(package);
        await db.SaveChangesAsync(ct);
        await packages.SyncAsync(db, ct);
        await audit.WriteAsync("package.own.delete", package.Name, "Paket mit allen Versionen gelöscht. Auf den Geräten bleibt das Programm installiert.", ct);
        logger.LogInformation("Eigene Pakete: {By} hat „{Name}“ gelöscht", by, package.Name);
        return null;
    }

    public async Task<string?> DeleteVersionAsync(Guid id, string by, CancellationToken ct)
    {
        if (await db.OwnVersions.FirstOrDefaultAsync(v => v.Id == id, ct) is not { } version) return null;
        var package = await db.OwnPackages.AsNoTracking().FirstAsync(p => p.Id == version.PackageId, ct);
        if (UsedBy(packages.Book, OwnBook.KeyOf(package.Slug), version.Version) is { Count: > 0 } used) return $"Die Version {version.Version} ist fest eingetragen in: {string.Join(", ", used.Select(u => $"„{u}“"))}. Stell dort zuerst eine andere ein.";
        if (await db.OwnVersions.CountAsync(v => v.PackageId == package.Id, ct) == 1) return "Das ist die einzige Version. Lösche stattdessen das ganze Paket.";
        db.Remove(version);
        await db.SaveChangesAsync(ct);
        await packages.SyncAsync(db, ct);
        await audit.WriteAsync("package.own.version.delete", package.Name, $"Version {version.Version}", ct);
        logger.LogInformation("Eigene Pakete: {By} hat „{Name}“ {Version} gelöscht", by, package.Name, version.Version);
        return null;
    }

    /// <summary>
    /// Welche Versionen das Aufräumen löscht (ab 0.106.0 nach Zeitraum und Anzahl): Weg kommt nur, was älter als die Frist ist und nicht zu den letzten gehört.
    /// Die neueste freigegebene Version, alles im Test und was eine Konfiguration fest vorgibt, bleibt immer.
    /// </summary>
    /// <param name="uploaded">Wann eine Version hochgeladen wurde.</param>
    /// <param name="days">Frist in Tagen, 0 = nie löschen.</param>
    public static List<OwnItemVersion> Outdated(OwnItem item, Func<Guid, DateTimeOffset?> uploaded, Func<string, bool> used, int days, int versions, DateTimeOffset now)
        => days <= 0 ? [] : [.. item.Versions.Where(v => v.Released).Skip(Math.Max(1, versions)).Where(v => uploaded(v.Id) < now.AddDays(-days) && !used(v.Version))];

    private List<OwnItemVersion> Outdated(OwnItem item, IReadOnlyDictionary<Guid, DateTimeOffset> uploaded, int? days, int? versions)
        => Outdated(item, id => uploaded.TryGetValue(id, out var at) ? at : null, v => UsedBy(packages.Book, item.Key, v).Count > 0, days ?? settings.Limits.KeepDays, versions ?? settings.Limits.KeepVersions, time.GetUtcNow());

    /// <summary>Was das Aufräumen bei diesem Paket mit diesen Werten jetzt löschen würde, null = wie in den Einstellungen.</summary>
    public async Task<IReadOnlyList<string>> OutdatedAsync(Guid id, int? days, int? versions, CancellationToken ct)
        => orders.Book.Items.FirstOrDefault(i => i.Id == id) is not { } item ? []
            : [.. Outdated(item, await db.OwnVersions.AsNoTracking().Where(v => v.PackageId == id).ToDictionaryAsync(v => v.Id, v => v.CreatedUtc, ct), days, versions).Select(v => v.Version)];

    /// <summary>Eigene Werte eines Pakets für das Löschen alter Versionen, null = wie in den Einstellungen.</summary>
    public async Task<string?> KeepAsync(Guid id, int? days, int? versions, string by, CancellationToken ct)
    {
        if (OwnLimits.KeepProblem(days, versions) is { } problem) return problem;
        if (await db.OwnPackages.FirstOrDefaultAsync(p => p.Id == id, ct) is not { } package) return "Dieses Paket gibt es nicht mehr.";
        if (package.KeepDays == days && package.KeepVersions == versions) return null;
        string Text(int? d, int? v) => (d is null && v is null ? "wie in den Einstellungen, " : "") + OwnLimits.KeepText(d ?? settings.Limits.KeepDays, v ?? settings.Limits.KeepVersions);
        var change = $"Alte Versionen löschen: {Text(package.KeepDays, package.KeepVersions)} → {Text(days, versions)}";
        (package.KeepDays, package.KeepVersions, package.UpdatedUtc, package.UpdatedBy) = (days, versions, time.GetUtcNow(), by);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("package.own.keep", package.Name, change, ct);
        logger.LogInformation("Eigene Pakete: {By} hat bei „{Name}“ geändert: {Change}", by, package.Name, change);
        return null;
    }

    /// <summary>Löscht alte Versionen, siehe <see cref="Outdated(OwnItem, Func{Guid, DateTimeOffset?}, Func{string, bool}, int, int, DateTimeOffset)"/>.</summary>
    public async Task<int> PruneAsync(CancellationToken ct)
    {
        var own = await db.OwnPackages.AsNoTracking().Select(p => new { p.Id, p.KeepDays, p.KeepVersions }).ToDictionaryAsync(p => p.Id, ct);
        if (settings.Limits.KeepDays == 0 && own.Values.All(p => p.KeepDays is null or 0)) return 0;
        var uploaded = await db.OwnVersions.AsNoTracking().ToDictionaryAsync(v => v.Id, v => v.CreatedUtc, ct);
        var count = 0;
        foreach (var item in orders.Book.Items)
        {
            if (own.GetValueOrDefault(item.Id) is not { } p || Outdated(item, uploaded, p.KeepDays, p.KeepVersions) is not { Count: > 0 } old) continue;
            logger.LogInformation("Eigene Pakete, Aufräumen bei „{Name}“ ({Rule}): {Versions}", item.Name, OwnLimits.KeepText(p.KeepDays ?? settings.Limits.KeepDays, p.KeepVersions ?? settings.Limits.KeepVersions), string.Join(", ", old.Select(v => v.Version)));
            foreach (var v in old) if (await DeleteVersionAsync(v.Id, AuditLog.SystemActor, ct) is { } problem) logger.LogWarning("Eigene Pakete: „{Name}“ {Version} nicht gelöscht: {Problem}", item.Name, v.Version, problem); else count++;
        }
        return count;
    }

    // ---------- Vorschau ----------

    /// <summary>Füllt eine Zeile für ein Gerät aus, so wie sie dort liefe. Kennwörter bleiben verdeckt.</summary>
    /// <param name="file">Name des Installationsprogramms.</param>
    public async Task<OwnPreview> PreviewAsync(string line, string file, string kind, Guid device, CancellationToken ct)
    {
        var names = OwnPlaceholders.Names(line);
        var values = await DeviceFields.LoadAsync(db, protection, names, device, ct);
        var filled = OwnPlaceholders.Fill(line, values);
        var program = kind == InstallerKinds.Msi ? $"msiexec.exe /i \"{file}\"" : file;
        return new(program, filled.Parts, filled.Missing, OwnPlaceholders.Problem(line) ?? filled.Problem, [.. names.Select(n => values.GetValueOrDefault(n) is { } v ? new OwnSource(v.Field.TechName, v.Field.Name, v.Value is null ? null : v.Scope, v.Where, v.Secret, v.Field.Targets) : new OwnSource(n, null, null, null, false, []))]);
    }
}
