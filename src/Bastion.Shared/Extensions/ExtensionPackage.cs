using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;
using Bastion.Shared.Crypto;

namespace Bastion.Extensions;

/// <summary>Öffentlicher Ed25519-Schlüssel des Herausgebers. Mit dem privaten Teil sind die Agent-Releases und die Erweiterungen signiert.</summary>
public static class PublisherKey
{
    public const string Base64 = "eSng9lcgUYAwCz6DIEfzlGcamtwSnAeStmFmTnLUhT4=";
}

/// <summary>Beschreibung einer Erweiterung, manifest.json im Paket.</summary>
/// <param name="Api">Stand der Schnittstelle <see cref="IPackageSource"/>, gegen den sie gebaut ist.</param>
/// <param name="Id">Kurzname der Quelle, Teil der Paketkennungen „id:paket“.</param>
/// <param name="Entry">Klasse in extension.dll, die <see cref="IPackageSource"/> umsetzt. Leer bei der Art „package-repository“.</param>
/// <param name="Icon">Pfad (d) eines Symbols in 24 × 24.</param>
/// <param name="Always">Parameter, die die Quelle bei jedem Aufruf selbst setzt, als Hinweis im Dialog „Software installieren“.</param>
/// <param name="SelfPackage">Paket, aus dem die Paketverwaltung selbst besteht. Der Agent hält es von sich aus aktuell.</param>
/// <param name="SetupHint">Woher die Paketverwaltung beim Einrichten kommt.</param>
/// <param name="Notice">Muss vor dem Einschalten bestätigt werden.</param>
public sealed record ExtensionManifest(int Format, int Api, string Kind, string Id, string Name, string Version, string MinServer, string MinAgent, string? Entry,
    string Description, string? Icon = null, IReadOnlyList<string>? Always = null, string? SelfPackage = null, string? SetupHint = null, ExtensionNotice? Notice = null,
    ExtensionRepository? Repository = null);

/// <summary>Paketquelle, die eine Erweiterung der Art „package-repository“ mitbringt (ab 0.68.6). Code enthält sie nicht.</summary>
/// <param name="Manager">Paketverwaltung, für die sie gilt.</param>
public sealed record ExtensionRepository(string Manager, string Name, string Address);

public sealed record ExtensionNotice(string Title, string Text, string? More, IReadOnlyList<ExtensionLink>? Links, string Confirm);
public sealed record ExtensionLink(string Text, string Url);

/// <summary>Fehler in einer Erweiterung, der Text ist für die Oberfläche.</summary>
public sealed class ExtensionException(string message) : Exception(message);

/// <summary>
/// Datei einer Erweiterung: zwei Kopfzeilen (Kennung und Signatur), danach ein ZIP mit manifest.json und extension.dll. Die Signatur deckt das
/// ganze ZIP ab. Server und Agent prüfen sie beide mit <see cref="PublisherKey"/>, bevor sie den Inhalt lesen.
/// </summary>
public sealed partial record ExtensionPackage(ExtensionManifest Manifest, byte[] Assembly, string Sha256)
{
    public const string Header = "BASTION-ADDON 1";
    public const int Api = 1, MaxBytes = 4 * 1024 * 1024;
    /// <summary>Eigene Paketverwaltung mit Code oder nur eine weitere Quelle für eine, die Bastion schon kennt.</summary>
    public const string PackageSourceKind = "package-source", RepositoryKind = "package-repository";
    /// <summary>Paketverwaltungen, denen eine Erweiterung eine Quelle hinzufügen kann. Als eigene Paketverwaltung ist der Kurzname vergeben.</summary>
    public static readonly IReadOnlySet<string> Extensible = new HashSet<string>(StringComparer.Ordinal) { "choco" };

    /// <summary>Kurznamen, die Bastion selbst verwendet.</summary>
    public static readonly IReadOnlySet<string> BuiltIn = new HashSet<string>(StringComparer.Ordinal)
        { "winget", "apt", "dnf", "zypper", "pacman", "brew", "cask", "snap", "flatpak", "mau", "flathub", "office", "windows", "service", "macos", "adopt", "takeover", "without", "msproducts", "store", "vendor", "docker", "firmware", "sparkle", "brewadopt", "packages", "apk", "opkg", "pkg", "opnsense", "truenas", "plugin", "homeassistant", "own" };

    [GeneratedRegex(@"^[a-z][a-z0-9]{1,15}\z")] private static partial Regex IdPattern();
    [GeneratedRegex(@"^[A-Za-z0-9 .,\-]{1,600}\z")] private static partial Regex IconPattern();
    [GeneratedRegex(@"^\d{1,4}\.\d{1,4}\.\d{1,4}\z")] private static partial Regex VersionPattern();
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.+_-]{0,127}\z")] private static partial Regex PackagePattern();

    public static bool IsId(string? value) => value is not null && IdPattern().IsMatch(value) && !BuiltIn.Contains(value);
    public static bool IsPackage(string? value) => value is not null && PackagePattern().IsMatch(value);

    /// <summary>Was signiert wird. Eigener Kontext, damit keine andere Signatur des Herausgebers hier passt.</summary>
    public static byte[] Payload(ReadOnlySpan<byte> zip) => Encoding.UTF8.GetBytes($"bastion-addon:v1\n{Convert.ToHexStringLower(SHA256.HashData(zip))}");

    /// <exception cref="ExtensionException">Mit einem Text für die Oberfläche.</exception>
    public static ExtensionPackage Open(byte[] file, string publicKey = PublisherKey.Base64)
    {
        if (file.Length > MaxBytes) throw new ExtensionException("Die Datei ist zu groß für eine Erweiterung.");
        var first = Array.IndexOf(file, (byte)'\n');
        var second = first < 0 ? -1 : Array.IndexOf(file, (byte)'\n', first + 1);
        if (second < 0 || second > 200 || Encoding.ASCII.GetString(file, 0, first).TrimEnd('\r') != Header)
            throw new ExtensionException("Das ist keine signierte Erweiterung für Bastion.");
        var signature = new byte[Ed25519.SignatureSize + 3];
        var zip = file[(second + 1)..];
        if (!Convert.TryFromBase64String(Encoding.ASCII.GetString(file, first + 1, second - first - 1).Trim(), signature, out var n) || n != Ed25519.SignatureSize
            || !Ed25519.Verify(Convert.FromBase64String(publicKey), Payload(zip), signature[..n]))
            throw new ExtensionException("Die Erweiterung ist nicht vom Herausgeber von Bastion signiert oder wurde nachträglich verändert.");
        try
        {
            using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
            var manifest = JsonSerializer.Deserialize<ExtensionManifest>(Read(archive, "manifest.json"), JsonSerializerOptions.Web) ?? throw new JsonException();
            Validate(manifest);
            return new ExtensionPackage(manifest, manifest.Kind == RepositoryKind ? [] : Read(archive, "extension.dll"), Convert.ToHexStringLower(SHA256.HashData(file)));
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException) { throw new ExtensionException("Der Inhalt der Erweiterung ist nicht lesbar."); }
    }

    private static byte[] Read(ZipArchive archive, string name)
    {
        var entry = archive.GetEntry(name) ?? throw new ExtensionException($"In der Erweiterung fehlt {name}.");
        using var stream = entry.Open();
        // Die angegebene Länge kann falsch sein, deshalb zählt, was wirklich herauskommt.
        var buffer = new byte[MaxBytes + 1];
        var length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return length <= MaxBytes ? buffer[..length] : throw new ExtensionException($"{name} in der Erweiterung ist zu groß.");
    }

    private static bool IsRepository(ExtensionRepository? r) => r is not null && Extensible.Contains(r.Manager ?? "") && !string.IsNullOrWhiteSpace(r.Name) && r.Name.Length <= 40
        && Uri.TryCreate(r.Address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    internal static void Validate(ExtensionManifest m)
    {
        if (m.Format != 1 || m.Api > Api) throw new ExtensionException("Diese Erweiterung ist für eine neuere Version von Bastion. Bitte zuerst Bastion aktualisieren.");
        if (m.Api < Api) throw new ExtensionException("Diese Erweiterung ist für eine ältere Version von Bastion. Es braucht eine neuere Fassung der Erweiterung.");
        if (m.Kind is not (PackageSourceKind or RepositoryKind)) throw new ExtensionException("Diese Art von Erweiterung kennt Bastion nicht.");
        if (!IsId(m.Id) || string.IsNullOrWhiteSpace(m.Name) || m.Name.Length > 40 || (m.Kind == RepositoryKind ? !IsRepository(m.Repository) : string.IsNullOrWhiteSpace(m.Entry)) || string.IsNullOrWhiteSpace(m.Description)
            || !VersionPattern().IsMatch(m.Version ?? "") || !UpdateSignature.IsValidVersion(m.MinServer) || !UpdateSignature.IsValidVersion(m.MinAgent)
            || m.Icon is not null && !IconPattern().IsMatch(m.Icon) || m.SelfPackage is not null && !IsPackage(m.SelfPackage)
            || m.Notice is { } notice && (string.IsNullOrWhiteSpace(notice.Text) || string.IsNullOrWhiteSpace(notice.Confirm)
                || notice.Links?.Any(l => !Uri.TryCreate(l.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) == true))
            throw new ExtensionException("Die Angaben in der Erweiterung sind ungültig.");
    }
}
