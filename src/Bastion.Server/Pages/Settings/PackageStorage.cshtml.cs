using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.OwnPackages;
using Bastion.Server.OwnPackages.Storage;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using static Bastion.Server.Pages.Patching.IndexModel;

namespace Bastion.Server.Pages.Settings;

/// <summary>Einstellungen „Paketspeicher“ (ab 0.101.0): wo die Dateien eigener Pakete liegen, wie viel Platz sie bekommen und wie sie zu den Geräten kommen.</summary>
[RequirePermission(Permissions.SettingsStorageView, global: true, Change = Permissions.SettingsStorage)]
public sealed class PackageStorageModel(OwnStoreService stores, OwnFiles files, OwnSettings settings) : PageModel
{
    public static readonly int[] FileChoices = [1, 2, 5, 10], LocalChoices = [10, 20, 50, 100], FreeChoices = [2, 5, 10, 20], DayChoices = [30, 90, 180, 365], VersionChoices = [3, 5, 10, 20, 50], DownloadChoices = [1, 3, 5, 10], CacheChoices = [5, 10, 20, 50];

    public IReadOnlyList<StoreRow> Stores { get; private set; } = [];
    public OwnLimits Limits => settings.Limits;
    public long FreeHere { get; private set; }
    [TempData] public string? Message { get; set; }
    [TempData] public bool MessageBad { get; set; }

    /// <summary>Eigene Eingaben bleiben, wie sie sind. Sonst hieße ein Ordner „Pakete“ auf Englisch plötzlich anders.</summary>
    private static Raw? Own(string? text) => text is null ? null : new(text);
    private static JsonResult Answer(bool ok, string message) => new(new { ok, message = Texts.Say(message) });

    public async Task OnGetAsync(CancellationToken ct) => (Stores, FreeHere) = (await stores.ListAsync(ct), files.FreeHere());

    /// <summary>Der Zustand als Farbe und Wort.</summary>
    public static (string Style, string Text) State(StoreRow r) => r.Store.Error is not null ? ("bad", "Nicht erreichbar")
        : r.Store.Kind == StoreKinds.Local ? r.Locked ? ("warn", "Kein Schreibrecht") : ("ok", "Bereit") : r.Store.TestedUtc is null ? ("outline", "Noch nicht getestet") : r.Store.Kind == StoreKinds.Nfs && !r.Mounted ? ("bad", "Nicht eingebunden") : ("ok", "Verbunden");

    /// <summary>Belegt und frei in einem Satz.</summary>
    public string Usage(StoreRow r)
    {
        var used = r.Files == 0 ? "Noch leer" : $"{(r.Packages == 1 ? "1 Paket" : $"{r.Packages} Pakete")}, {OwnFiles.Size(r.Bytes)}";
        var free = r.Store.Kind == StoreKinds.Local ? FreeHere : r.Store.FreeBytes;
        return used + (r.Settings.Direct ? " · Geräte laden direkt" : free is { } f ? $" · noch {OwnFiles.Size(f)} frei" : "");
    }

    // ---------- Lesen ----------

    /// <summary>Alle Speicherorte mit Einstellungen und Zustand. Kennwörter und Schlüssel sind nie dabei, nur ob welche hinterlegt sind.</summary>
    public async Task<IActionResult> OnGetStoresAsync(CancellationToken ct)
    {
        var rows = await stores.ListAsync(ct);
        var free = files.FreeHere();
        return new JsonResult(new
        {
            ok = true,
            stores = rows.Select(r => new
            {
                r.Store.Id, name = Own(r.Store.Name), r.Store.Kind, r.Store.Standard, place = Own(r.Settings.Text(r.Store.Kind)), address = Own(r.Settings.Address), server = Own(r.Settings.Server), r.Settings.Port,
                share = Own(r.Settings.Share), folder = Own(r.Settings.Folder), user = Own(r.Settings.User), domain = Own(r.Settings.Domain), region = Own(r.Settings.Region), r.Settings.ByKey, r.Settings.Implicit, r.Settings.Direct, fingerprint = Own(r.Settings.Fingerprint),
                hasSecret = r.Store.Secret is not null, r.Packages, r.Files, r.Bytes,
                free = r.Store.Kind == StoreKinds.Local ? free : r.Store.FreeBytes, r.Mounted, r.Locked, owner = FolderStorage.Owner, tested = r.Store.TestedUtc?.ToUnixTimeMilliseconds(), error = r.Store.Error is { } e ? Texts.Say(e) : null,
            }),
        });
    }

    /// <summary>Alle eigenen Pakete mit dem Speicherort ihrer Dateien und dem Stand eines laufenden Umzugs.</summary>
    public async Task<IActionResult> OnGetPackagesAsync(CancellationToken ct)
        => new JsonResult(new
        {
            ok = true,
            packages = (await stores.PackagesAsync(ct)).Select(p => new { p.Id, name = Own(p.Name), p.Versions, files = p.Files.Select(f => new { f.Store, f.To, f.Size, f.Percent, error = f.Error is { } e ? Texts.Say(e) : null }) }),
        });

    // ---------- Speicherorte ----------

    private static StoreForm Form(Guid? id, string? kind, string? name, string? address, string? server, int? port, string? share, string? folder, string? user, string? domain, string? region, bool byKey, bool @implicit, bool direct,
        string? fingerprint, string? password, string? key, string? passphrase)
        => new(id, kind, name, new(address, server, port, share, folder, user, domain, region, byKey, @implicit, direct, fingerprint), new(password, key, passphrase));

    private static object Result(StoreTest t) => new { t.Ok, message = Texts.Say(t.Message), help = t.Help is null ? null : Texts.Say(t.Help), t.Fingerprint, t.Trust, t.Free };

    /// <summary>Prüft die Verbindung mit einer Testdatei, ohne etwas zu speichern.</summary>
    /// <param name="id">Speicherort, dessen hinterlegte Zugangsdaten gelten, wenn keine neuen angegeben sind.</param>
    public async Task<IActionResult> OnPostTryAsync(Guid? id, string? kind, string? address, string? server, int? port, string? share, string? folder, string? user, string? domain, string? region, bool byKey, bool @implicit, bool direct,
        string? fingerprint, string? password, string? key, string? passphrase, CancellationToken ct)
        => new JsonResult(Result(await stores.TestAsync(Form(id, kind, null, address, server, port, share, folder, user, domain, region, byKey, @implicit, direct, fingerprint, password, key, passphrase), ct)));

    /// <summary>Legt einen Speicherort an oder ändert ihn und prüft gleich die Verbindung.</summary>
    /// <param name="id">Leer = ein neuer.</param>
    /// <param name="kind">s3, smb, nfs, sftp, ftps, webdav oder local. Beim Ändern bleibt die Art.</param>
    /// <param name="address">S3 und WebDAV: Adresse mit https://, bei AWS leer. SMB: die Freigabe, zum Beispiel \\server\freigabe.</param>
    /// <param name="share">S3: Name des Buckets.</param>
    /// <param name="user">S3: Access-Key.</param>
    /// <param name="password">S3: Secret-Key. Leer = beim Ändern bleibt das hinterlegte.</param>
    /// <param name="key">SFTP: privater Schlüssel, zusammen mit byKey.</param>
    /// <param name="implicit">FTPS: verschlüsselt ab dem ersten Byte.</param>
    /// <param name="direct">S3: Geräte laden mit einem befristeten Link direkt vom Speicher.</param>
    /// <param name="fingerprint">Zertifikat oder Schlüssel des Servers, dem Bastion vertrauen soll.</param>
    public async Task<IActionResult> OnPostSaveAsync(Guid? id, string? kind, string? name, string? address, string? server, int? port, string? share, string? folder, string? user, string? domain, string? region, bool byKey, bool @implicit, bool direct,
        string? fingerprint, string? password, string? key, string? passphrase, CancellationToken ct)
    {
        var (problem, saved, test) = await stores.SaveAsync(Form(id, kind, name, address, server, port, share, folder, user, domain, region, byKey, @implicit, direct, fingerprint, password, key, passphrase), ct);
        return problem is not null ? Answer(false, problem)
            : new JsonResult(new { ok = true, id = saved, message = Texts.Say(test!.Ok ? "Gespeichert. Die Verbindung steht." : "Gespeichert, aber die Verbindung steht noch nicht."), test = Result(test) });
    }

    /// <summary>Prüft einen gespeicherten Speicherort.</summary>
    public async Task<IActionResult> OnPostTestAsync(Guid id, CancellationToken ct) => new JsonResult(Result(await stores.TestAsync(id, ct)));

    /// <summary>Neue Pakete landen ab jetzt hier.</summary>
    public async Task<IActionResult> OnPostStandardAsync(Guid id, CancellationToken ct) => await stores.StandardAsync(id, ct) is { } problem ? Answer(false, problem) : Answer(true, "Neue Pakete landen jetzt hier.");

    /// <summary>Löscht einen leeren Speicherort in Bastion. Am Speicherort selbst bleibt alles, wie es ist.</summary>
    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        (Message, MessageBad) = await stores.DeleteAsync(id, ct) is { } problem ? (problem, true) : ("Speicherort gelöscht.", false);
        return RedirectToPage();
    }

    // ---------- Umziehen ----------

    /// <summary>Zieht Pakete von einem Speicherort zum anderen um. Das läuft im Hintergrund, Installationen gehen währenddessen weiter.</summary>
    /// <param name="packages">Nur diese Pakete, leer = alle.</param>
    public async Task<IActionResult> OnPostMoveAsync(Guid from, Guid to, Guid[]? packages, CancellationToken ct)
        => await stores.MoveAsync(from, to, packages, ct) is { Problem: { } problem } ? Answer(false, problem) : Answer(true, "Der Umzug läuft.");

    /// <summary>Hält alle Umzüge an. Was noch nicht umgezogen ist, bleibt, wo es ist.</summary>
    public async Task<IActionResult> OnPostStopAsync(CancellationToken ct)
        => Answer(true, await stores.StopAsync(ct) == 0 ? "Es zieht gerade nichts um." : "Angehalten. Was noch nicht umgezogen ist, bleibt, wo es ist.");

    // ---------- Grenzen ----------

    /// <summary>Grenzen für eigene Pakete.</summary>
    /// <param name="maxFile">Größte Datei in GB.</param>
    /// <param name="localMax">Platz im lokalen Speicher in GB, 0 = unbegrenzt.</param>
    /// <param name="keepFree">So viele GB bleiben auf dem Server immer frei.</param>
    /// <param name="keepDays">Abgelöste Versionen frühestens nach so vielen Tagen löschen, 0 = nie.</param>
    /// <param name="keepVersions">So viele der letzten Versionen bleiben, egal wie alt sie sind.</param>
    /// <param name="downloads">So viele Geräte laden gleichzeitig, 0 = unbegrenzt.</param>
    /// <param name="cache">Zwischenspeicher in GB, 0 = aus.</param>
    public async Task<IActionResult> OnPostLimitsAsync(int? maxFile, int? localMax, int? keepFree, int? keepDays, int? keepVersions, int? downloads, int? cache, CancellationToken ct)
    {
        var old = settings.Limits;
        var problem = await stores.LimitsAsync(new(maxFile ?? old.MaxFile, localMax ?? old.LocalMax, keepFree ?? old.KeepFree, keepDays ?? old.KeepDays, downloads ?? old.Downloads, cache ?? old.Cache, keepVersions ?? old.KeepVersions), ct);
        (Message, MessageBad) = problem is null ? ("Einstellungen gespeichert.", false) : (problem, true);
        return RedirectToPage();
    }
}
