using System.Collections.Concurrent;
using System.Security.Cryptography;
using Bastion.Server.Agents;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Updates;

/// <summary>Ein Zusatzprogramm im Server-Image: ZIP plus Versionsdatei.</summary>
public sealed record AgentTool(string Name, string Rid, string Path, string Version, long SizeBytes, string Sha256);

/// <summary>
/// Zusatzprogramme für Windows-Agents, die beim Bau des Server-Images mit eingepackt werden
/// (Verzeichnis <c>tools</c> neben der Server-DLL): portable PowerShell 7 und ffmpeg (LGPL-Build).
/// Dateien: <c>{name}-{rid}.zip</c> und <c>{name}-{rid}.version</c>.
/// </summary>
public sealed class AgentToolCatalog(UpdateSigningKey signingKey, IOptions<BastionOptions> options)
{
    public static readonly IReadOnlyList<string> Names = ["pwsh", "ffmpeg", Connect];
    /// <summary>„Bastion Connect“ bekommen nur PCs, die ein Techniker als eigenen verknüpft hat.</summary>
    public const string Connect = "connect";
    public static readonly IReadOnlyList<string> Rids = ["win-x64", "win-arm64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64"];

    private readonly ConcurrentDictionary<string, (DateTime Stamp, long Size, string Hash)> _hashes = new();

    public static string Directory => System.IO.Path.Combine(AppContext.BaseDirectory, "tools");

    /// <summary>Name und Runtime-ID nur aus den festen Listen, nie direkt aus der Anfrage.</summary>
    public AgentTool? Find(string? name, string? rid)
    {
        var n = Names.FirstOrDefault(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
        var r = Rids.FirstOrDefault(x => string.Equals(x, rid, StringComparison.OrdinalIgnoreCase));
        if (n is null || r is null) return null;
        var path = System.IO.Path.Combine(Directory, $"{n}-{r}.zip");
        var info = new FileInfo(path);
        var versionFile = System.IO.Path.Combine(Directory, $"{n}-{r}.version");
        if (!info.Exists || !File.Exists(versionFile)) return null;
        var version = File.ReadAllText(versionFile).Trim();
        if (version.Length is 0 or > 64 || version.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) return null;

        var stamp = info.LastWriteTimeUtc;
        var cached = _hashes.GetValueOrDefault(path);
        if (cached.Hash is null || cached.Stamp != stamp || cached.Size != info.Length)
        {
            using var stream = info.OpenRead();
            cached = (stamp, info.Length, Convert.ToHexStringLower(SHA256.HashData(stream)));
            _hashes[path] = cached;
        }
        return new AgentTool(n, r, path, version, info.Length, cached.Hash);
    }

    /// <summary>Signierte Angebote für einen Agent (leer, wenn Auto-Update aus ist oder es nichts gibt).</summary>
    public IReadOnlyList<ToolOfferDto> OffersFor(string? runtimeIdentifier)
    {
        if (!options.Value.AgentAutoUpdate || !signingKey.IsLoaded) return [];
        var offers = new List<ToolOfferDto>();
        foreach (var name in Names)
        {
            if (name != Connect && Offer(name, runtimeIdentifier) is { } offer) offers.Add(offer);
        }
        return offers;
    }

    /// <summary>Einzelnes Angebot, unabhängig vom automatischen Update; null, wenn es das Programm für die Plattform nicht gibt.</summary>
    public ToolOfferDto? Offer(string name, string? runtimeIdentifier)
        => signingKey.IsLoaded && Find(name, runtimeIdentifier) is { } tool
            ? new ToolOfferDto(tool.Name, tool.Version, tool.Rid, tool.Sha256, tool.SizeBytes, signingKey.SignTool(tool.Name, tool.Rid, tool.Version, tool.Sha256))
            : null;
}
