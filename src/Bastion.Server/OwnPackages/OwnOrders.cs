using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Server.CustomFields;
using Bastion.Server.Data;
using Bastion.Server.Packages;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.OwnPackages;

/// <summary>Angaben für den Auftrag an das Gerät oder warum es keinen gibt.</summary>
/// <param name="Missing">Felder ohne Wert. Dann startet nichts.</param>
/// <param name="Problem">Warum es sonst nicht geht.</param>
public sealed record OwnBuilt(IReadOnlyDictionary<string, string>? Args, IReadOnlyList<string> Missing, string? Problem);

/// <summary>Alle eigenen Pakete im Speicher und was sich daraus an die Geräte schicken lässt (ab 0.101.0).</summary>
public sealed class OwnOrders(IDataProtectionProvider protection, UpdateSigningKey key, OwnFiles files, TimeProvider time, ILogger<OwnOrders> logger)
{
    private const string Purpose = "Bastion.OwnPackages.Arguments.v1";
    /// <summary>So lange gilt ein Link direkt zum Speicher.</summary>
    private static readonly TimeSpan LinkLife = TimeSpan.FromHours(2);
    /// <summary>Danach nimmt der Agent den Auftrag nicht mehr. Großzügig, denn die Uhr am Gerät kann falsch gehen.</summary>
    private static readonly TimeSpan OrderLife = TimeSpan.FromDays(7);

    private volatile OwnBook _book = OwnBook.Empty;
    public OwnBook Book => _book;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
        => _book = OwnBook.Of(await db.OwnPackages.AsNoTracking().Include(p => p.Versions).ToListAsync(ct));

    public string Protect(string args) => args.Length == 0 ? "" : protection.CreateProtector(Purpose).Protect(args);
    public string Unprotect(string stored)
    {
        if (stored.Length == 0) return "";
        try { return protection.CreateProtector(Purpose).Unprotect(stored); }
        catch (CryptographicException ex) { logger.LogWarning(ex, "Eigene Pakete: Parameter nicht lesbar"); return ""; }
    }

    /// <summary>Was die Geräte für eigene Pakete mitbringen.</summary>
    public async Task<Dictionary<Guid, OwnSide>> SidesAsync(BastionDbContext db, IReadOnlyCollection<Guid> agents, CancellationToken ct)
    {
        var book = _book;
        if (book.Items.Count == 0) return [];
        var devices = await db.Agents.AsNoTracking().Where(a => agents.Contains(a.Id) && a.OsPlatform == "windows" && a.SmallJson == null).Select(a => new { a.Id, a.AgentVersion, Customer = (Guid?)a.Site!.CustomerId }).ToListAsync(ct);
        var known = (await db.OwnInstalls.AsNoTracking().Where(i => agents.Contains(i.AgentId)).ToListAsync(ct)).ToLookup(i => i.AgentId);
        return devices.ToDictionary(d => d.Id, d => new OwnSide(Agents.AgentFeatures.Supports(d.AgentVersion, Agents.AgentFeatures.OwnPackagesMinVersion) ? book : null, d.Customer, known[d.Id].ToDictionary(i => i.PackageId, i => new OwnKnown(i.Version, i.Shown))));
    }

    /// <summary>Stellt den Auftrag für genau ein Gerät zusammen und unterschreibt ihn.</summary>
    /// <param name="installed">Was davon gerade auf dem Gerät ist.</param>
    /// <param name="installedAs">Eigener Name aus der Konfiguration.</param>
    public async Task<OwnBuilt> BuildAsync(BastionDbContext db, PackageJobEntity j, InstalledPackage? installed, string? installedAs, CancellationToken ct)
    {
        static OwnBuilt No(string why) => new(null, [], why);
        if (_book.Find(j.PackageId) is not { } item) return No("Das Paket gibt es in Bastion nicht mehr.");
        var customer = await db.Agents.AsNoTracking().Where(a => a.Id == j.AgentId).Select(a => (Guid?)a.Site!.CustomerId).FirstOrDefaultAsync(ct);
        if (!item.For(customer)) return No("Das Paket gilt nur für einen anderen Kunden.");
        var uninstall = j.Action == PackageRules.Uninstall;
        var wanted = uninstall ? item.Find(installed?.Version) ?? item.Newest ?? item.Versions.FirstOrDefault() : j.Version is null ? item.Newest : item.Find(j.Version);
        if (wanted is null) return No(j.Version is null ? "Von diesem Paket ist noch keine Version freigegeben." : $"Die Version {j.Version} gibt es nicht mehr.");
        if (!uninstall && !wanted.Released && j.Occasion != PackageRules.Test) return No($"Die Version {wanted.Version} ist nicht freigegeben.");
        var version = await db.OwnVersions.AsNoTracking().Include(v => v.Files).FirstOrDefaultAsync(v => v.Id == wanted.Id, ct);
        if (version is null) return No($"Die Version {wanted.Version} gibt es nicht mehr.");

        // Auch ohne Auftrag ans Gerät sollen History und „Installationsfehler“ die Version nennen.
        if (!uninstall) j.Version = version.Version;
        var line = uninstall ? Unprotect(version.UninstallArgs) : j.Parameters ?? Unprotect(version.InstallArgs);
        var filled = OwnPlaceholders.Fill(line, await DeviceFields.LoadAsync(db, protection, OwnPlaceholders.Names(line), j.AgentId, ct));
        if (filled.Missing.Count > 0) return new(null, filled.Missing, null);
        if (filled.Text is null) return No(filled.Problem ?? "Die Parameter lassen sich nicht ausfüllen.");

        List<OwnPackageFile> list = [];
        // Zum Deinstallieren reicht meist, was das Programm am Gerät hinterlassen hat.
        if (!uninstall || OwnPlaceholders.UsesFolder(line) || item.Unlisted && line.Length > 0)
        {
            var hashes = version.Files.Select(f => f.Sha256).ToList();
            var sizes = await db.OwnFiles.AsNoTracking().Where(f => hashes.Contains(f.Sha256)).ToDictionaryAsync(f => f.Sha256, f => f.Size, ct);
            foreach (var f in version.Files.OrderBy(f => f.Position)) list.Add(new(f.Name, f.Sha256, sizes[f.Sha256], await files.DirectAsync(db, f.Sha256, LinkLife, ct)));
        }
        OwnPackageOrder order = new(j.Id, j.AgentId, item.Key, item.Name, version.Version, j.Action, version.Kind, list, uninstall && line.Length == 0 ? null : filled.Text, filled.Secrets,
            version.TimeoutMinutes, OwnPackageRules.Codes(version.CodesJson), item.Match(installedAs), version.Shown, version.ProductCode, item.Unlisted, time.GetUtcNow() + OrderLife);
        var json = JsonSerializer.Serialize(order, OwnPackaging.Json);
        Dictionary<string, string> args = new() { ["op"] = j.Action, ["id"] = item.Key, ["name"] = item.Name, ["why"] = PackageRules.Why(j), [OwnPackaging.OrderArg] = json, [OwnPackaging.SignatureArg] = key.SignOwnPackage(json) };
        if (j.RunAs == PackageRules.User) args["runAs"] = "user";
        if (j is { RunAs: PackageRules.User, Session: { } session }) args["session"] = session.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new(args, [], null);
    }

    /// <summary>Merkt sich nach einem Erfolg, was auf dem Gerät steht und wie sich das Programm dort nennt. So erkennt Bastion es auch auf Geräten, auf denen es jemand von Hand installiert hat.</summary>
    public async Task LearnAsync(BastionDbContext db, PackageJobEntity j, InstallReportDto report, CancellationToken ct)
    {
        if (!report.Ok || _book.Find(j.PackageId) is not { } item) return;
        if (j.Action == PackageRules.Uninstall)
        {
            await db.OwnInstalls.Where(i => i.AgentId == j.AgentId && i.PackageId == item.Id).ExecuteDeleteAsync(ct);
            return;
        }
        if (item.Find(j.Version) is not { } done) return;
        var program = report.Program is { Name.Length: > 0 and <= 400, Id.Length: <= 1000 } p ? p : null;
        var shown = program is null ? null : ProgramMatch.VersionOf(program) is { Length: <= 128 } s ? s : null;
        var row = await db.OwnInstalls.FirstOrDefaultAsync(i => i.AgentId == j.AgentId && i.PackageId == item.Id, ct);
        // Steht dort noch dasselbe wie vor dem Update, hat das Programm seine Angabe nicht geändert. Daraus lässt sich die neue Version nicht erkennen.
        var telling = shown is not null && (ProgramVersion.Same(shown, done.Version) || shown != row?.Shown && !ProgramVersion.Same(shown, j.FromVersion));
        if (row is null) db.OwnInstalls.Add(row = new() { AgentId = j.AgentId, PackageId = item.Id });
        (row.Version, row.Shown, row.AtUtc) = (done.Version, shown, time.GetUtcNow());
        var learned = false;
        if (program is not null && item is { Unlisted: false })
        {
            var (package, version) = (await db.OwnPackages.FirstAsync(x => x.Id == item.Id, ct), await db.OwnVersions.FirstAsync(v => v.Id == done.Id, ct));
            var bare = ProgramMatch.Bare(program.Name);
            if (package.InstalledAs is null && bare.Length is >= 3 and <= 200 && package.FoundNames.Count < OwnPackageRules.MaxNames && !item.Match().Names.Any(n => ProgramMatch.Same(n, program.Name)))
            {
                package.FoundNames = [.. package.FoundNames, bare];
                learned = true;
            }
            if (version.Shown is null && telling) { version.Shown = shown; learned = true; }
            if (version.ProductCode is null && program.Id.Split('|', 2) is [_, ['{', .., '}'] code] && Guid.TryParse(code, out _)) { version.ProductCode = code; learned = true; }
            if (learned) logger.LogInformation("Eigene Pakete: „{Name}“ {Version} heißt in der Programmliste „{Program}“ {Shown}", item.Name, done.Version, program.Name, shown ?? "ohne Version");
        }
        await db.SaveChangesAsync(ct);
        if (learned) await LoadAsync(db, ct);
    }

    /// <summary>Schließt Installationsfehler, die sich am Gerät inzwischen erledigt haben, zum Beispiel weil jemand das Programm von Hand installiert hat.</summary>
    /// <param name="software">Lückenlose Software-Liste aus dem Inventar.</param>
    public async Task CloseAsync(BastionDbContext db, Guid agent, IReadOnlyList<SoftwareDto> software, DateTimeOffset now, CancellationToken ct)
    {
        var open = await db.InstallFailures.AsNoTracking().Where(f => f.AgentId == agent && f.FixedUtc == null && f.Source == OwnPackaging.Manager).Select(f => new { f.Id, f.Key, f.Action, f.Version, f.Title }).ToListAsync(ct);
        if (open.Count == 0) return;
        var side = (await SidesAsync(db, [agent], ct)).GetValueOrDefault(agent);
        var done = open.Where(f => _book.Find(f.Key) is not { } item || side is not null && Settled(item, side, software, f.Action, f.Version)).ToList();
        if (done.Count == 0) return;
        var ids = done.ConvertAll(f => f.Id);
        await db.InstallFailures.Where(f => ids.Contains(f.Id)).ExecuteUpdateAsync(s => s.SetProperty(f => f.FixedUtc, now), ct);
        logger.LogInformation("Eigene Pakete: Fehler auf {Agent} erledigt, {Names}", agent, string.Join(", ", done.Select(f => f.Title)));
    }

    /// <summary>Hat das Gerät inzwischen, was der gescheiterte Auftrag wollte?</summary>
    internal static bool Settled(OwnItem item, OwnSide side, IReadOnlyList<SoftwareDto> software, string action, string? wanted)
    {
        // Ohne Eintrag in der Programmliste lässt sich von außen nichts erkennen.
        if (item.Unlisted) return false;
        var here = side.Find(item, null, software);
        if (action == PackageRules.Uninstall) return here is null;
        return here is { Version.Length: > 0 } && (wanted ?? item.Newest?.Version) is { } version && ProgramVersion.Compare(here.Version, version) >= 0;
    }
}
