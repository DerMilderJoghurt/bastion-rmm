using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Updates;

/// <summary>Inhalt von manifest.json in einem Agent-Paket (scripts/build-agent-package.sh).</summary>
/// <param name="MinServer">Älteste Version des Webdienstes, mit der dieser Agent arbeitet.</param>
public sealed record AgentPackageManifest(int Format, string Kind, string Version, string? MinServer, string? Notes, Dictionary<string, string> Files);

/// <summary>Fehler im hochgeladenen Paket, der Text ist für die Oberfläche.</summary>
public sealed class AgentPackageException(string message) : Exception(message);

/// <summary>
/// Prüft ein hochgeladenes Agent-Paket (ab 0.59.0). Der Server signiert es danach mit seinem Schlüssel und alle Agents führen es aus.
/// Deshalb muss die Prüfsumme der Datei mit der übereinstimmen, die getrennt davon mitgeteilt wurde.
/// </summary>
public static class AgentPackageUpload
{
    public const long MaxBytes = 768L * 1024 * 1024;
    private const long MaxFile = 200L * 1024 * 1024;

    /// <summary>Nur Hex-Zeichen, damit eine kopierte Zeile mit Leerzeichen oder Dateinamen dahinter auch passt.</summary>
    public static string? NormalizeHash(string? value)
    {
        var first = value?.Trim().Split([' ', '\t', '\n', '\r'], 2)[0].ToLowerInvariant();
        return first is { Length: 64 } && first.All(char.IsAsciiHexDigitLower) ? first : null;
    }

    /// <summary>Schreibt den Datenstrom in eine Datei und vergleicht die Prüfsumme.</summary>
    public static async Task ReceiveAsync(Stream body, string target, string expected, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var file = File.Create(target))
        {
            var buffer = new byte[128 * 1024];
            long total = 0;
            int read;
            while ((read = await body.ReadAsync(buffer, ct)) > 0)
            {
                if ((total += read) > MaxBytes) throw new AgentPackageException("Die Datei ist zu groß für ein Agent-Paket.");
                hash.AppendData(buffer, 0, read);
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }
        if (Convert.ToHexStringLower(hash.GetHashAndReset()) != expected)
            throw new AgentPackageException("Die Prüfsumme stimmt nicht. Die Datei ist beschädigt oder nicht die, zu der die Prüfsumme gehört. Es wurde nichts übernommen.");
    }

    /// <summary>Prüft Manifest und Inhalt und legt die Pakete je Plattform in <paramref name="target"/> ab.</summary>
    public static async Task<AgentPackageManifest> ExtractAsync(string bundle, string target, string serverVersion, CancellationToken ct)
    {
        try
        {
            using var zip = ZipFile.OpenRead(bundle);
            var manifest = await ReadManifestAsync(zip, ct);
            Validate(manifest, serverVersion);
            Directory.CreateDirectory(target);
            foreach (var platform in AgentPackageCatalog.Contents)
            {
                if (!manifest.Files.TryGetValue(platform.Rid, out var expected)) continue;
                // Der Dateiname kommt aus der festen Plattformliste, nie aus dem Paket.
                var entry = zip.GetEntry(platform.FileName) ?? throw new AgentPackageException($"{platform.FileName} fehlt im Paket.");
                if (entry.Length > MaxFile) throw new AgentPackageException($"{platform.FileName} ist zu groß.");
                var path = Path.Combine(target, platform.FileName);
                await using (var source = entry.Open())
                await using (var file = File.Create(path))
                    await CopyLimitedAsync(source, file, ct);
                await using (var check = File.OpenRead(path))
                    if (!string.Equals(Convert.ToHexStringLower(await SHA256.HashDataAsync(check, ct)), expected, StringComparison.OrdinalIgnoreCase))
                        throw new AgentPackageException($"{platform.FileName} passt nicht zur Prüfsumme im Paket.");
                if (!ContainsAgent(path, platform)) throw new AgentPackageException($"{platform.FileName} enthält keinen Agent.");
            }
            return manifest;
        }
        catch (InvalidDataException) { throw new AgentPackageException("Die Datei ist kein lesbares Agent-Paket."); }
    }

    private static async Task<AgentPackageManifest> ReadManifestAsync(ZipArchive zip, CancellationToken ct)
    {
        var entry = zip.GetEntry("manifest.json");
        if (entry is null || entry.Length > 64 * 1024) throw new AgentPackageException("Das ist kein Agent-Paket von Bastion (manifest.json fehlt).");
        await using var stream = entry.Open();
        try { return await JsonSerializer.DeserializeAsync<AgentPackageManifest>(stream, JsonSerializerOptions.Web, ct) ?? throw new JsonException(); }
        catch (JsonException) { throw new AgentPackageException("manifest.json im Paket ist nicht lesbar."); }
    }

    internal static void Validate(AgentPackageManifest m, string serverVersion)
    {
        if (m.Format != 1) throw new AgentPackageException("Dieses Paketformat kennt der Webdienst noch nicht. Bitte zuerst den Webdienst aktualisieren.");
        if (m.Kind != Data.AgentReleaseEntity.AgentKind) throw new AgentPackageException($"„{m.Kind}“ lässt sich hier nicht hochladen, nur Agent-Pakete.");
        // Die Version wird Teil eines Ordnernamens: nur Ziffern, Punkte und ein einfacher Zusatz.
        if (!UpdateSignature.IsValidVersion(m.Version) || m.Version.Length > 32 || !m.Version.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') || m.Version.Contains(".."))
            throw new AgentPackageException("Die Version im Paket ist ungültig.");
        if (m.MinServer is not null && (!UpdateSignature.IsValidVersion(m.MinServer) || UpdateSignature.CompareVersions(serverVersion, m.MinServer) < 0))
            throw new AgentPackageException($"Agent {m.Version} braucht den Webdienst ab Version {m.MinServer}, hier läuft {serverVersion}.");
        if (m.Files is not { Count: > 0 } || m.Files.Keys.Any(rid => AgentPackageCatalog.Contents.All(p => p.Rid != rid)))
            throw new AgentPackageException("Das Paket nennt keine oder unbekannte Plattformen.");
    }

    private static async Task CopyLimitedAsync(Stream source, Stream target, CancellationToken ct)
    {
        var buffer = new byte[128 * 1024];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            if ((total += read) > MaxFile) throw new AgentPackageException("Eine Datei im Paket ist zu groß.");
            await target.WriteAsync(buffer.AsMemory(0, read), ct);
        }
    }

    private static bool ContainsAgent(string path, AgentPlatform platform)
    {
        if (platform.IsWindows || platform.Os == AgentOs.Screen)
        {
            var program = platform.IsWindows ? "bastion-agent.exe" : "bastion-agent";
            using var zip = ZipFile.OpenRead(path);
            return zip.Entries.Any(e => e.FullName.TrimStart('.', '/') == program && e.Length > 0);
        }
        using var tar = new TarReader(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));
        while (tar.GetNextEntry() is { } entry)
            if (entry.Name.TrimStart('.', '/') == "bastion-agent" && entry.Length > 0) return true;
        return false;
    }
}
