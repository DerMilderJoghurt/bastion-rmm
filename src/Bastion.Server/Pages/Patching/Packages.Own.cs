using Bastion.Server.Assignments;
using Bastion.Server.CustomFields;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.OwnPackages;
using Bastion.Server.Packages;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static Bastion.Server.Pages.Patching.IndexModel;

namespace Bastion.Server.Pages.Patching;

/// <summary>Eigene Pakete (ab 0.101.0): hochladen, Versionen, Test, Freigabe und Vorschau. Parameter sieht nur, wer die Pakete verwalten darf, darin kann ein Lizenzschlüssel stehen.</summary>
public sealed partial class PackagesModel
{
    private const string NoPackage = "Dieses Paket gibt es nicht mehr.", NoVersion = "Diese Version gibt es nicht mehr.", NoUpload = "Die Datei ist nicht mehr da. Bitte noch einmal hochladen.";
    /// <summary>Name für Uploads, sie gehören dem, der sie angefangen hat.</summary>
    private string Login => User.Identity?.Name ?? "";

    private static object? Codes(string json, string meaning) => string.Join(", ", OwnPackageRules.Codes(json).Where(c => c.Means == meaning).Select(c => c.Code));
    /// <summary>test, released oder old = freigegeben, aber es gibt eine neuere freigegebene.</summary>
    private static string StateOf(OwnItem item, OwnItemVersion v) => !v.Released ? "test" : item.Newest == v ? "released" : "old";
    /// <summary>„Freigegeben“ heißt bei Druckern auf Englisch etwas anderes, deshalb der Zusatz.</summary>
    public static string ReleasedText => Texts.Say("Freigegeben (Check)").Replace(" (Check)", "", StringComparison.Ordinal);
    private static string StateText(string state) => state switch { "test" => "Im Test", "released" => ReleasedText, _ => "Älter" };

    private List<OwnItem> Seen(EffectiveAccess access) => [.. ownOrders.Book.Items.Where(i => i.Customer is null || access.Has(Permissions.UpdatesViewOwn, i.Customer))];

    /// <summary>Wo welche Version installiert ist, nur auf Geräten, die der Benutzer sehen darf.</summary>
    private async Task<Dictionary<string, List<InstalledPackage>>> InstalledAsync(EffectiveAccess access, CancellationToken ct)
    {
        var devices = await VisibleAsync(access, Of(OwnPackaging.Manager)!, ct);
        var stands = await packages.StandsAsync(db, [.. devices.Select(d => d.Id)], ct);
        return stands.Values.SelectMany(s => s.Packages.Values.Where(p => OwnBook.IsOwn(p.Id))).GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
    }

    // ---------- Liste ----------

    /// <summary>Alle eigenen Pakete mit neuester Version, Stand und Größe.</summary>
    public async Task<IActionResult> OnGetOwnListAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var manage = access.HasGlobal(Permissions.Any.PackagesManage);
        var items = Seen(access);
        var ids = items.ConvertAll(i => i.Id);
        var rows = (await db.OwnPackages.AsNoTracking().Include(p => p.Versions).ThenInclude(v => v.Files).Where(p => ids.Contains(p.Id)).ToListAsync(ct)).ToDictionary(p => p.Id);
        var sizes = await db.OwnFiles.AsNoTracking().ToDictionaryAsync(f => f.Sha256, f => f, ct);
        var customers = await db.Customers.AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct);
        var names = customers.ToDictionary(c => c.Id, c => c.Name);
        var here = await InstalledAsync(access, ct);
        long Size(OwnVersionEntity v) => v.Files.Sum(f => sizes.GetValueOrDefault(f.Sha256)?.Size ?? 0);
        var stores = await db.OwnStores.AsNoTracking().OrderByDescending(s => s.Standard).ThenBy(s => s.Name).ToListAsync(ct);
        var standard = stores.Find(s => s.Standard);
        return new JsonResult(new
        {
            ok = true, manage,
            rows = items.Where(i => rows.ContainsKey(i.Id)).Select(i =>
            {
                var p = rows[i.Id];
                var top = p.Versions.Find(v => v.Id == i.Versions[0].Id)!;
                var there = here.GetValueOrDefault(i.Key) ?? [];
                return new
                {
                    p.Id, package = new Raw(i.Key), name = new Raw(p.Name), description = new Raw(p.Description), version = new Raw(top.Version), versionId = top.Id, released = new Raw(i.Newest?.Version ?? ""), versions = p.Versions.Count,
                    kind = top.Kind, kindText = InstallerKinds.Label(top.Kind), size = Size(top), customerId = p.CustomerId, customer = new Raw(p.CustomerId is { } c ? names.GetValueOrDefault(c) ?? "" : ""),
                    state = top.ReleasedUtc is null ? "test" : "released", stateText = StateText(top.ReleasedUtc is null ? "test" : "released"), by = new Raw(top.CreatedBy), at = Ms(top.CreatedUtc), installed = there.Count, updates = there.Count(x => x.Available is not null),
                    configs = OwnPackageService.UsedBy(packages.Book, i.Key).Select(x => new Raw(x)), list = i.Versions.Where(v => v.Released).Select(v => new Raw(v.Version)), error = top.Files.Select(f => sizes.GetValueOrDefault(f.Sha256)?.Error).FirstOrDefault(e => e is not null),
                };
            }),
            total = rows.Values.SelectMany(p => p.Versions).SelectMany(v => v.Files).Select(f => f.Sha256).Distinct().Sum(f => sizes.GetValueOrDefault(f)?.Size ?? 0), count = rows.Values.Sum(p => p.Versions.Count), free = manage ? standard?.Kind == Bastion.Server.OwnPackages.Storage.StoreKinds.Local ? ownFiles.FreeHere() : standard?.FreeBytes : null, store = new Raw(manage ? standard?.Name ?? "" : ""),
            kinds = InstallerKinds.All.Select(k => new { k.Key, k.Label, k.Short, install = new Raw(k.Install), uninstall = new Raw(k.Uninstall), k.Hint }),
            stores = manage ? stores.Select(s => new { s.Id, name = new Raw(s.Name), s.Standard }) : [],
            customers = manage ? customers.Select(c => new { c.Id, name = new Raw(c.Name) }) : [], piece = OwnUploads.Piece, maxFile = ownSettings.Limits.MaxFile * OwnLimits.Gb, maxExtra = OwnPackageRules.MaxExtra,
        });
    }

    /// <summary>Ein Paket mit allen Versionen und Dateien. Parameter stehen nur dabei, wenn der Benutzer eigene Pakete verwalten darf.</summary>
    /// <param name="package">Kennung aus der Liste.</param>
    public async Task<IActionResult> OnGetOwnPackageAsync(Guid package, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (Seen(access).Find(i => i.Id == package) is not { } item || await db.OwnPackages.AsNoTracking().Include(p => p.Versions).ThenInclude(v => v.Files).FirstOrDefaultAsync(p => p.Id == package, ct) is not { } p) return Answer(false, NoPackage);
        var manage = access.HasGlobal(Permissions.Any.PackagesManage);
        var hashes = p.Versions.SelectMany(v => v.Files).Select(f => f.Sha256).Distinct().ToList();
        var files = await db.OwnFiles.AsNoTracking().Where(f => hashes.Contains(f.Sha256)).ToDictionaryAsync(f => f.Sha256, ct);
        var stores = await db.OwnStores.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var here = (await InstalledAsync(access, ct)).GetValueOrDefault(item.Key) ?? [];
        var tests = p.Versions.Select(v => v.TestJobId).OfType<Guid>().ToList();
        var jobs = (await db.PackageJobs.AsNoTracking().Where(j => tests.Contains(j.Id)).ToListAsync(ct)).ToDictionary(j => j.Id);
        var devices = (await VisibleAsync(access, Of(OwnPackaging.Manager)!, ct, [.. jobs.Values.Select(j => j.AgentId)])).ToDictionary(d => d.Id);
        return new JsonResult(new
        {
            ok = true, manage, p.Id, package = new Raw(item.Key), name = new Raw(p.Name), description = new Raw(p.Description), customerId = p.CustomerId, customer = new Raw(p.CustomerId is { } c ? await db.Customers.Where(x => x.Id == c).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? "" : ""), installedAs = new Raw(p.InstalledAs ?? ""), found = p.FoundNames.Select(n => new Raw(n)), p.Unlisted,
            released = new Raw(item.Newest?.Version ?? ""), configs = OwnPackageService.UsedBy(packages.Book, item.Key).Select(x => new Raw(x)),
            keep = manage ? new { days = p.KeepDays, versions = p.KeepVersions, allDays = ownSettings.Limits.KeepDays, allVersions = ownSettings.Limits.KeepVersions, due = (await ownPackages.OutdatedAsync(p.Id, p.KeepDays, p.KeepVersions, ct)).Select(x => new Raw(x)) } : null,
            versions = item.Versions.Select(i => (Item: i, Row: p.Versions.Find(v => v.Id == i.Id)!)).Where(x => x.Row is not null).Select(x =>
            {
                var v = x.Row;
                var all = v.Files.OrderBy(f => f.Position).ToList();
                var job = v.TestJobId is { } id ? jobs.GetValueOrDefault(id) : null;
                return new
                {
                    v.Id, version = new Raw(v.Version), state = StateOf(item, x.Item), stateText = StateText(StateOf(item, x.Item)), v.Kind, kindText = InstallerKinds.Label(v.Kind), mark = new Raw(v.Mark ?? ""), signer = new Raw(v.Signer ?? ""), publisher = new Raw(v.Publisher ?? ""), v.Arch, shown = new Raw(v.Shown ?? ""),
                    size = all.Sum(f => files.GetValueOrDefault(f.Sha256)?.Size ?? 0), installed = here.Count(h => ProgramVersion.Same(h.Version, v.Version)), created = Ms(v.CreatedUtc), createdBy = new Raw(v.CreatedBy), releasedAt = v.ReleasedUtc is { } r ? Ms(r) : (long?)null, releasedBy = new Raw(v.ReleasedBy ?? ""),
                    install = manage ? new Raw(ownOrders.Unprotect(v.InstallArgs)) : null, uninstall = manage ? new Raw(ownOrders.Unprotect(v.UninstallArgs)) : null, timeout = v.TimeoutMinutes, okCodes = Codes(v.CodesJson, OwnExitCode.Fine), rebootCodes = Codes(v.CodesJson, OwnExitCode.Reboot),
                    files = all.Select(f => new { name = new Raw(f.Name), sha = f.Sha256, size = files.GetValueOrDefault(f.Sha256)?.Size ?? 0, store = new Raw(files.GetValueOrDefault(f.Sha256)?.StoreId is { } s ? stores.GetValueOrDefault(s) ?? "" : ""), error = files.GetValueOrDefault(f.Sha256)?.Error }),
                    usedBy = OwnPackageService.UsedBy(packages.Book, item.Key, v.Version).Select(n => new Raw(n)),
                    test = job is null || !devices.TryGetValue(job.AgentId, out var d) ? null : new { job = job.Id, device = new Raw(d.Name), agent = d.Id, job.State, stateText = PackageRules.Label(PackageRules.States, job.State), at = Ms(job.AtUtc), from = new Raw(job.FromVersion ?? ""), message = new Raw(Texts.Say(job.Message ?? "")) },
                };
            }),
        });
    }

    // ---------- Hochladen ----------

    /// <summary>Beginnt einen Upload. Danach kommt die Datei in Stücken.</summary>
    /// <param name="first">true = das Installationsprogramm, false = eine Zusatzdatei.</param>
    /// <param name="store">Speicherort, leer = der Standard.</param>
    public async Task<IActionResult> OnPostOwnUploadAsync(string? name, long size, bool? first, Guid? store, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PackagesManageEdit, ct)) return Denied(Permissions.PackagesManageEdit);
        var (problem, upload) = await ownUploads.StartAsync(db, Login, name, size, first != false, store, ct);
        return problem is not null ? Answer(false, problem) : new JsonResult(new { ok = true, upload = upload!.Id, piece = OwnUploads.Piece });
    }

    /// <summary>Nimmt das nächste Stück einer Datei an, es steht im Körper der Anfrage. Nach dem letzten kommt zurück, was die Datei über sich verrät.</summary>
    /// <param name="offset">So viele Bytes sind schon da.</param>
    public async Task<IActionResult> OnPostOwnPieceAsync([FromQuery] Guid upload, [FromQuery] long offset, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PackagesManageEdit, ct)) return Denied(Permissions.PackagesManageEdit);
        if (ownUploads.Find(upload, Login) is not { } u) return Answer(false, NoUpload);
        if (HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = OwnUploads.Piece + 1024;
        if (await ownUploads.AppendAsync(u, offset, Request.Body, ct) is { } problem) return Answer(false, problem);
        if (u.Done < u.Size) return new JsonResult(new { ok = true, done = u.Done });
        if (Path.GetExtension(u.Name).ToLowerInvariant() is not (".msi" or ".exe") || ownUploads.Read(u) is not { } f) return new JsonResult(new { ok = true, done = u.Done, facts = (object?)null });
        var guess = InstallerReader.FromFileName(u.Name);
        return new JsonResult(new
        {
            ok = true, done = u.Done,
            facts = new
            {
                f.Kind, @short = InstallerKinds.Find(f.Kind)?.Short, mark = new Raw(f.Mark ?? ""), name = new Raw(f.Name ?? guess.Name ?? ""), nameRead = f.Name is not null, version = new Raw(f.Version ?? guess.Version ?? ""), versionRead = f.Version is not null, signer = new Raw(f.Signer ?? ""), publisher = new Raw(f.Publisher ?? ""), f.Arch,
                file = Path.GetExtension(u.Name).TrimStart('.').ToUpperInvariant(),
            },
        });
    }

    /// <summary>Verwirft einen Upload, zum Beispiel wenn jemand das Fenster schließt.</summary>
    public async Task<IActionResult> OnPostOwnDropAsync(Guid upload, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PackagesManageEdit, ct)) return Denied(Permissions.PackagesManageEdit);
        if (ownUploads.Find(upload, Login) is { } u) ownUploads.Drop(u);
        return Answer(true, "Verworfen.");
    }

    // ---------- Speichern ----------

    /// <summary>Legt ein Paket oder eine Version an oder ändert sie. Eine neue Version ist erst einmal im Test, verteilt wird sie nach der Freigabe.</summary>
    /// <param name="package">Leer = ein neues Paket.</param>
    /// <param name="versionId">Leer = eine neue Version.</param>
    /// <param name="upload">Kennung des hochgeladenen Installationsprogramms. Leer = beim Ändern bleibt es.</param>
    /// <param name="extras">Zusatzdateien, mit Komma getrennt: Kennung eines Uploads oder Prüfsumme einer Datei, die schon dabei ist. „none“ = keine, leer = sie bleiben.</param>
    /// <param name="kind">msi, inno, nsis, installshield, burn, squirrel, msiexe oder exe = unbekannt. Leer = wie erkannt.</param>
    /// <param name="install">Parameter für die Installation, mit Platzhaltern in doppelten geschweiften Klammern.</param>
    /// <param name="customer">Nur für diesen Kunden, leer = für alle.</param>
    /// <param name="unlisted">true = das Programm hinterlässt keinen Eintrag in der Programmliste.</param>
    public async Task<IActionResult> OnPostOwnSaveAsync(Guid? package, Guid? versionId, Guid? upload, string? extras, string? name, string? version, string? description, string? kind, string? installedAs, string? install, string? uninstall, Guid? customer, Guid? store, int? timeout, string? okCodes, string? rebootCodes, bool? unlisted, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PackagesManageEdit, ct)) return Denied(Permissions.PackagesManageEdit);
        if (kind is not null && InstallerKinds.Find(kind) is null) return Answer(false, "Diesen Installer-Typ gibt es nicht.");
        var (problem, saved, row) = await ownPackages.SaveAsync(new(package, versionId, upload, extras is null ? null : extras == "none" ? [] : Split(extras), name, version, description, kind, installedAs, install, uninstall, customer, store, timeout, okCodes, rebootCodes, unlisted == true), Login, By, ct);
        if (problem is not null) return Answer(false, problem);
        var said = row!.ReleasedUtc is not null ? $"„{saved!.Name}“ {row.Version} gespeichert. Die Version bleibt freigegeben." : $"„{saved!.Name}“ {row.Version} gespeichert. Verteilt wird die Version erst, wenn du sie freigibst.";
        return new JsonResult(new { ok = true, message = Texts.Say(said), id = saved.Id, version = row.Id });
    }

    /// <summary>Gibt eine Version zum Verteilen frei oder nimmt die Freigabe zurück.</summary>
    public async Task<IActionResult> OnPostOwnReleaseAsync(Guid version, bool? release, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PackagesManageRelease, ct)) return Denied(Permissions.PackagesManageRelease);
        return await ownPackages.ReleaseAsync(version, release != false, By, ct) is { } problem ? Answer(false, problem) : Answer(true, release != false ? "Freigegeben. Ab jetzt verteilen die Konfigurationen diese Version." : "Freigabe zurückgenommen. Installierte Programme bleiben, wie sie sind.");
    }

    /// <summary>Installiert eine Version auf einem Gerät zum Ausprobieren, auch wenn sie noch nicht freigegeben ist.</summary>
    /// <param name="runAs">system oder user.</param>
    public async Task<IActionResult> OnPostOwnTestAsync(Guid version, Guid device, string? runAs, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PackagesManageTest, ct)) return Denied(Permissions.PackagesManageTest);
        runAs ??= PackageRules.System;
        if (runAs is not (PackageRules.System or PackageRules.User)) return Answer(false, "Dieses Konto gibt es hier nicht.");
        var access = await userAccess.GetAsync(ct);
        if ((await VisibleAsync(access, Of(OwnPackaging.Manager)!, ct, [device])).FirstOrDefault() is not { } d) return Answer(false, "Dieses Gerät gibt es nicht mehr.");
        if (!access.Has(Permissions.SoftwareInstallNew, d.Customer)) return Denied(Permissions.SoftwareInstallNew);
        var (problem, job) = await ownPackages.TestAsync(version, device, runAs, By, ct);
        if (problem is not null) return Answer(false, problem);
        await audit.WriteAsync("package.own.test", job!.Name, $"Version {job.Version} auf {d.Name}{(runAs == PackageRules.User ? ", als angemeldeter Benutzer" : "")}", ct);
        _ = Task.Run(() => packages.RunAsync(CancellationToken.None), CancellationToken.None);
        return Answer(true, tracker.IsConnected(device) ? $"Der Testlauf auf {d.Name} läuft." : $"{d.Name} ist offline. Der Testlauf beginnt, sobald das Gerät wieder da ist.", job.Id);
    }

    /// <summary>Löscht ein Paket mit allen Versionen. Auf den Geräten bleibt das Programm installiert.</summary>
    public async Task<IActionResult> OnPostOwnDeleteAsync(Guid package, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PackagesManageDelete, ct)) return Denied(Permissions.PackagesManageDelete);
        return await ownPackages.DeleteAsync(package, By, ct) is { } problem ? Answer(false, problem) : Answer(true, "Paket gelöscht. Auf den Geräten bleibt das Programm installiert.");
    }

    public async Task<IActionResult> OnPostOwnDeleteVersionAsync(Guid version, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PackagesManageDelete, ct)) return Denied(Permissions.PackagesManageDelete);
        return await ownPackages.DeleteVersionAsync(version, By, ct) is { } problem ? Answer(false, problem) : Answer(true, "Version gelöscht.");
    }

    /// <summary>Welche alten Versionen Bastion mit diesen Werten jetzt löschen würde. Gelöscht und gespeichert wird dabei nichts.</summary>
    /// <param name="days">Frist in Tagen, 0 = nie, leer = wie in den Einstellungen.</param>
    /// <param name="versions">So viele der letzten Versionen bleiben, leer = wie in den Einstellungen.</param>
    public async Task<IActionResult> OnGetOwnKeepAsync(Guid package, int? days, int? versions, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PackagesManageDelete, ct)) return Denied(Permissions.PackagesManageDelete);
        return OwnLimits.KeepProblem(days, versions) is { } problem ? Answer(false, problem) : new JsonResult(new { ok = true, due = (await ownPackages.OutdatedAsync(package, days, versions, ct)).Select(x => new Raw(x)) });
    }

    /// <summary>Legt für ein Paket fest, wann Bastion alte Versionen löscht.</summary>
    /// <param name="days">Frist in Tagen, 0 = nie, leer = wie in den Einstellungen.</param>
    /// <param name="versions">So viele der letzten Versionen bleiben, leer = wie in den Einstellungen.</param>
    public async Task<IActionResult> OnPostOwnKeepAsync(Guid package, int? days, int? versions, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PackagesManageDelete, ct)) return Denied(Permissions.PackagesManageDelete);
        return await ownPackages.KeepAsync(package, days, versions, By, ct) is { } problem ? Answer(false, problem) : Answer(true, "Gespeichert.");
    }

    // ---------- Platzhalter und Vorschau ----------

    /// <summary>Eigene Felder, die sich als Platzhalter in Parameter einsetzen lassen.</summary>
    public async Task<IActionResult> OnGetOwnFieldsAsync(CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PackagesManageEdit, ct)) return Denied(Permissions.PackagesManageEdit);
        string[] windows = ["server", "client"];
        var fields = (await CustomFieldService.OrderedAsync(db, ct)).Select(f => f.Field).Where(f => f.Targets.Exists(t => t is "customer" or "site" || windows.Contains(t)));
        return new JsonResult(new
        {
            ok = true, folder = OwnPackaging.Folder, canCreate = (await userAccess.GetAsync(ct)).HasGlobal(Permissions.CustomFieldsManageEdit),
            rows = fields.Select(f => new { name = new Raw(f.Name), tech = new Raw(f.TechName), secret = f.Type == "password", customer = f.Targets.Contains("customer"), site = f.Targets.Contains("site"), device = f.Targets.Exists(windows.Contains), description = new Raw(f.Description) }),
        });
    }

    /// <summary>Zeigt, welche Zeile auf einem Gerät liefe. Kennwörter bleiben verdeckt.</summary>
    /// <param name="line">Parameter mit Platzhaltern.</param>
    /// <param name="file">Name des Installationsprogramms.</param>
    public async Task<IActionResult> OnPostOwnPreviewAsync(string? line, string? file, string? kind, Guid device, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PackagesManageEdit, ct)) return Denied(Permissions.PackagesManageEdit);
        if ((await VisibleAsync(await userAccess.GetAsync(ct), Of(OwnPackaging.Manager)!, ct, [device])).FirstOrDefault() is not { } d) return Answer(false, "Dieses Gerät gibt es nicht mehr.");
        var p = await ownPackages.PreviewAsync(line ?? "", OwnPackageRules.FileName(file) ?? "setup.exe", kind ?? InstallerKinds.Unknown, device, ct);
        var site = await db.Agents.AsNoTracking().Where(a => a.Id == device).Select(a => a.SiteId).FirstOrDefaultAsync(ct);
        return new JsonResult(new
        {
            ok = true, device = new Raw(d.Name), program = new Raw(p.Program), problem = p.Problem, missing = p.Missing.Select(m => new Raw(m)),
            parts = p.Parts.Select(x => new { text = new Raw(x.Kind switch { "folder" => OwnFolder, "missing" => Texts.Say("fehlt"), _ => x.Text }), x.Kind }),
            sources = p.Sources.Select(s => new { name = new Raw(s.Name), label = new Raw(s.Label ?? ""), known = s.Label is not null, s.Scope, where = new Raw(s.Where ?? ""), s.Secret, fix = s.Scope is null ? Fix(s, d.Customer, site, device) : null }),
        });
    }

    /// <summary>Wo der fehlende Wert am besten hinkommt: so weit oben wie möglich.</summary>
    private static object? Fix(OwnSource s, Guid? customer, Guid? site, Guid device) => s.Label is null ? null : s.Targets.Contains("customer") && customer is not null ? new { text = "Beim Kunden eintragen", href = $"/customers/{customer}?tab=fields" }
        : s.Targets.Contains("site") && site is not null ? new { text = "Am Standort eintragen", href = $"/sites/{site}" } : new { text = "Am Gerät eintragen", href = $"/devices/{device}?tab=custom" };

    /// <summary>Welche Felder einem nicht gestarteten Auftrag gefehlt haben, wo sie sich ausfüllen lassen und wann es der Zeitplan wieder versucht. Werte stehen nicht dabei.</summary>
    public async Task<IActionResult> OnGetOwnMissingAsync(Guid job, CancellationToken ct)
    {
        if (await db.PackageJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == job && j.Source == OwnPackaging.Manager, ct) is not { } j) return Answer(false, "Diesen Auftrag gibt es nicht mehr.");
        if ((await VisibleAsync(await userAccess.GetAsync(ct), Of(OwnPackaging.Manager)!, ct, [j.AgentId])).FirstOrDefault() is not { } d) return Answer(false, "Dieses Gerät gibt es nicht mehr.");
        var config = packages.Book.Configs.FirstOrDefault(c => c.Id == j.ConfigId);
        var uninstall = j.Action == PackageRules.Uninstall;
        var item = ownOrders.Book.Find(j.PackageId);
        var wanted = item?.Find(j.Version) ?? item?.Newest;
        var version = wanted is null ? null : await db.OwnVersions.AsNoTracking().FirstOrDefaultAsync(v => v.Id == wanted.Id, ct);
        var line = !uninstall && config is not null && PackageRules.Packages(config).Find(p => p.Id.Equals(j.PackageId, StringComparison.OrdinalIgnoreCase))?.Parameters is { } own ? own : version is null ? "" : ownOrders.Unprotect(uninstall ? version.UninstallArgs : version.InstallArgs);
        var open = (await ownPackages.PreviewAsync(line, "setup.exe", version?.Kind ?? InstallerKinds.Unknown, j.AgentId, ct)).Sources.Where(s => s.Scope is null).ToList();
        var next = config is { Enabled: true, Auto: true } && packages.Book.Active(j.AgentId).Any(h => h.Config.Id == config.Id) ? Bastion.Server.Patching.Timetable.Next(config, d.Zone, time.GetUtcNow(), d.Boot) : null;
        return new JsonResult(new { ok = true, fields = open.Select(s => new { name = new Raw(s.Label ?? s.Name), known = s.Label is not null, fix = Fix(s, d.Customer, d.Site, j.AgentId) }), next = next is { } at ? Ms(at) : (long?)null });
    }

    /// <summary>Zu welchen Kunden die Geräte dieser Zuweisungen gehören. Ein Paket für einen Kunden passt nur in Konfigurationen, die allein für ihn gelten.</summary>
    /// <param name="assignments">Kennungen, mit Komma getrennt.</param>
    public async Task<IActionResult> OnGetOwnReachAsync(string? assignments, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.PatchingManageConfigs, ct)) return Denied(Permissions.PatchingManageConfigs);
        var ids = Split(assignments).Select(x => Guid.TryParse(x, out var g) ? g : default).ToHashSet();
        if (ids.Count == 0) return new JsonResult(new { ok = true, customers = Array.Empty<Guid?>() });
        var (entities, evaluator, facts) = await AssignmentPick.LoadAsync(db, db.Agents.Where(a => a.RemovalRequestedUtc == null && a.OsPlatform == "windows"), ct);
        var targets = AssignmentTargets.Of(entities).Where(t => t.Active && ids.Contains(t.Id)).ToList();
        var hit = facts.Where(f => targets.Exists(t => evaluator.Matches(t, f))).Select(f => f.Id).ToHashSet();
        var owners = await db.Agents.AsNoTracking().Where(a => a.OsPlatform == "windows").Select(a => new { a.Id, Customer = (Guid?)a.Site!.CustomerId }).ToListAsync(ct);
        return new JsonResult(new { ok = true, customers = owners.Where(a => hit.Contains(a.Id)).Select(a => a.Customer).Distinct() });
    }

    /// <summary>So sieht der Paketordner am Gerät aus. Die letzte Stelle ist bei jedem Auftrag eine andere.</summary>
    private const string OwnFolder = @"C:\ProgramData\BastionRMM\own-packages\…";
}
