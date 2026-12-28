using Bastion.Server.Data;
using Bastion.Server.Packages;
using Bastion.Shared.Contracts;

namespace Bastion.Server.OwnPackages;

/// <summary>Ein eigenes Paket, so wie es verteilt wird.</summary>
/// <param name="Versions">Die neueste zuerst.</param>
public sealed record OwnItem(Guid Id, string Slug, string Name, Guid? Customer, string? InstalledAs, IReadOnlyList<string> FoundNames, bool Unlisted, IReadOnlyList<OwnItemVersion> Versions)
{
    public string Key => OwnBook.KeyOf(Slug);
    /// <summary>Neueste freigegebene Version.</summary>
    public OwnItemVersion? Newest => Versions.FirstOrDefault(v => v.Released);
    public OwnItemVersion? Find(string? version) => Versions.FirstOrDefault(v => v.Version == version) ?? Versions.FirstOrDefault(v => ProgramVersion.Same(v.Version, version));
    public bool For(Guid? customer) => Customer is null || Customer == customer;

    /// <param name="installedAs">Eigener Name aus einer Konfiguration, er geht dem am Paket vor.</param>
    public OwnPackageMatch Match(string? installedAs = null)
        => new([.. Versions.Select(v => v.ProductCode).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)], installedAs ?? InstalledAs, [.. FoundNames.Prepend(Name).Distinct(StringComparer.OrdinalIgnoreCase)]);

    /// <summary>Welche Version des Pakets hinter dem steht, was die Programmliste nennt.</summary>
    /// <param name="known">Was Bastion dort zuletzt selbst installiert hat.</param>
    public string VersionOf(SoftwareDto program, OwnKnown? known)
    {
        var shown = ProgramMatch.VersionOf(program) ?? "";
        if (known is not null && (known.Shown ?? "") == shown) return known.Version;
        if (Versions.FirstOrDefault(v => v.ProductCode is { } code && program.Id.EndsWith("|" + code, StringComparison.OrdinalIgnoreCase)) is { } exact) return exact.Version;
        return Versions.FirstOrDefault(v => v.Shown is { Length: > 0 } s && ProgramVersion.Same(s, shown))?.Version ?? shown;
    }
}

/// <param name="Shown">So nennt sich diese Version in der Programmliste.</param>
public sealed record OwnItemVersion(Guid Id, string Version, string Kind, bool Released, string? ProductCode, string? Shown);

/// <summary>Was Bastion auf einem Gerät selbst installiert hat.</summary>
public sealed record OwnKnown(string Version, string? Shown);

/// <summary>Alle eigenen Pakete zu einem Zeitpunkt.</summary>
public sealed class OwnBook
{
    public static readonly OwnBook Empty = new([]);
    private readonly Dictionary<string, OwnItem> _byKey;

    public OwnBook(IEnumerable<OwnItem> items)
    {
        Items = [.. items.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)];
        _byKey = Items.ToDictionary(i => i.Key, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<OwnItem> Items { get; }
    public OwnItem? Find(string? key) => key is null ? null : _byKey.GetValueOrDefault(key);

    public static string KeyOf(string slug) => $"{OwnPackaging.Manager}:{slug}";
    public static bool IsOwn(string? key) => key?.StartsWith(OwnPackaging.Manager + ":", StringComparison.OrdinalIgnoreCase) == true;

    public static OwnBook Of(IEnumerable<OwnPackageEntity> packages) => new(packages.Select(p => new OwnItem(p.Id, p.Slug, p.Name, p.CustomerId, p.InstalledAs, p.FoundNames, p.Unlisted,
        [.. p.Versions.OrderByDescending(v => v.Version, Comparer<string>.Create(ProgramVersion.Compare)).ThenByDescending(v => v.CreatedUtc).Select(v => new OwnItemVersion(v.Id, v.Version, v.Kind, v.ReleasedUtc is not null, v.ProductCode, v.Shown))])));
}

/// <summary>Was ein Gerät für eigene Pakete mitbringt, siehe <see cref="PackageStand"/>.</summary>
/// <param name="Book">null = das Gerät kann keine eigenen Pakete installieren.</param>
/// <param name="Known">Je Paket, was Bastion dort zuletzt installiert hat.</param>
public sealed record OwnSide(OwnBook? Book, Guid? Customer, IReadOnlyDictionary<Guid, OwnKnown> Known)
{
    /// <summary>Warum sich ein Paket hier nicht verteilen lässt, siehe <see cref="PackageRules.Skips"/>. null = es geht.</summary>
    public string? Problem(ConfigPackage p) => Book is null ? PackageRules.OldAgent : Book.Find(p.Id) is not { } item ? PackageRules.Gone : !item.For(Customer) ? PackageRules.OtherCustomer
        : (p.Version is null ? item.Newest : item.Find(p.Version)) is not { Released: true } ? PackageRules.Unreleased : null;

    public InstalledPackage? Find(OwnItem item, string? installedAs, IReadOnlyList<SoftwareDto> software)
    {
        var known = Known.GetValueOrDefault(item.Id);
        if (item.Unlisted) return known is null ? null : Seen(item, item.Name, known.Version);
        return ProgramMatch.Find(software, item.Match(installedAs)) is { } program ? Seen(item, program.Name, item.VersionOf(program, known)) : null;
    }

    private static InstalledPackage Seen(OwnItem item, string name, string version)
        // Ohne erkennbare Version bliebe das Update für immer offen.
        => new(item.Key, name, version, item.Newest is { } newest && version.Length > 0 && char.IsAsciiDigit(version.FirstOrDefault(char.IsLetterOrDigit)) && ProgramVersion.Compare(newest.Version, version) > 0 ? newest.Version : null);
}
