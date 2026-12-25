using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Agents;

/// <summary>
/// Small: der kleine Agent in Go für Firewalls, NAS, Router und Linux ohne systemd (ab 0.81.0).
/// Screen: kein Agent, sondern der .NET-Teil für den Bildschirm unter Linux und macOS (ab 0.82.0), siehe <see cref="Updates.ScreenPackages"/>.
/// </summary>
public enum AgentOs { Windows, Linux, MacOs, Small, Screen }

/// <summary>Eine Zielplattform des Agents, z. B. linux-x64.</summary>
public sealed record AgentPlatform(string Rid, AgentOs Os, string Name, string Architecture)
{
    public bool IsWindows => Os == AgentOs.Windows;
    public bool IsSmall => Os == AgentOs.Small;
    /// <summary>Unter diesem Namen sucht das Installations-Skript sein Paket: x64 oder arm64, beim kleinen Agent die ganze Kennung.</summary>
    public string ListName => IsSmall ? Rid : Rid.Split('-')[1];
    private bool IsZip => IsWindows || Os == AgentOs.Screen;
    public string FileName => $"bastion-agent-{Rid}{(IsZip ? ".zip" : ".tar.gz")}";
    public string ContentType => IsZip ? "application/zip" : "application/gzip";
}

/// <summary>Ein vorhandenes Agent-Paket auf dem Server.</summary>
public sealed record AgentPackage(AgentPlatform Platform, string Path, long SizeBytes, DateTime BuiltUtc, string Sha256);

/// <summary>
/// Agent-Pakete, die beim Bau des Server-Images mit eingepackt werden (Verzeichnis <c>agents</c>
/// neben der Server-DLL, änderbar über <c>Bastion:AgentPackagesPath</c>).
/// </summary>
public sealed class AgentPackageCatalog(IOptions<BastionOptions> options, IWebHostEnvironment env)
{
    public static readonly IReadOnlyList<AgentPlatform> Platforms =
    [
        new("win-x64", AgentOs.Windows, "Windows", "x64"),
        new("win-arm64", AgentOs.Windows, "Windows", "ARM64"),
        new("linux-x64", AgentOs.Linux, "Linux", "x64"),
        new("linux-arm64", AgentOs.Linux, "Linux", "ARM64"),
        new("osx-x64", AgentOs.MacOs, "macOS", "Intel"),
        new("osx-arm64", AgentOs.MacOs, "macOS", "Apple Silicon"),
        new("go-freebsd-x64", AgentOs.Small, "FreeBSD, OPNsense, pfSense", "x64"),
        new("go-freebsd-x86", AgentOs.Small, "FreeBSD, OPNsense, pfSense", "32 Bit"),
        new("go-freebsd-arm64", AgentOs.Small, "FreeBSD, OPNsense, pfSense", "ARM64"),
        new("go-freebsd-arm", AgentOs.Small, "FreeBSD, OPNsense, pfSense", "ARM 32 Bit"),
        new("go-linux-x64", AgentOs.Small, "NAS, Router, kleines Linux", "x64"),
        new("go-linux-x86", AgentOs.Small, "NAS, Router, kleines Linux", "32 Bit"),
        new("go-linux-arm64", AgentOs.Small, "NAS, Router, kleines Linux", "ARM64"),
        new("go-linux-arm", AgentOs.Small, "NAS, Router, kleines Linux", "ARM 32 Bit"),
        new("go-linux-mips", AgentOs.Small, "NAS, Router, kleines Linux", "MIPS"),
        new("go-linux-mipsle", AgentOs.Small, "NAS, Router, kleines Linux", "MIPS Little Endian"),
        new("go-linux-mips64", AgentOs.Small, "NAS, Router, kleines Linux", "MIPS64"),
        new("go-linux-mips64le", AgentOs.Small, "NAS, Router, kleines Linux", "MIPS64 Little Endian"),
        new("go-linux-riscv64", AgentOs.Small, "NAS, Router, kleines Linux", "RISC-V"),
    ];

    /// <summary>Bildschirmteile. Sie stecken im selben Paket, sind aber nichts zum Installieren und stehen deshalb nicht in <see cref="Platforms"/>.</summary>
    public static readonly IReadOnlyList<AgentPlatform> Screens =
    [
        new("screen-linux-x64", AgentOs.Screen, "Linux", "x64"),
        new("screen-linux-arm64", AgentOs.Screen, "Linux", "ARM64"),
        new("screen-osx-x64", AgentOs.Screen, "macOS", "Intel"),
        new("screen-osx-arm64", AgentOs.Screen, "macOS", "Apple Silicon"),
    ];

    /// <summary>Alles, was in einem Agent-Paket stecken kann.</summary>
    public static IEnumerable<AgentPlatform> Contents => Platforms.Concat(Screens);

    private readonly ConcurrentDictionary<string, (DateTime Stamp, long Size, string Hash)> _hashes = new();

    public string Directory
    {
        get
        {
            var configured = options.Value.AgentPackagesPath;
            if (string.IsNullOrWhiteSpace(configured))
                return System.IO.Path.Combine(AppContext.BaseDirectory, "agents");
            return System.IO.Path.IsPathRooted(configured) ? configured : System.IO.Path.Combine(env.ContentRootPath, configured);
        }
    }

    public static AgentPlatform? FindPlatform(string? rid)
        => Platforms.FirstOrDefault(p => string.Equals(p.Rid, rid, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Kennung des Pakets, das zu einem Gerät passt. Es gilt, was der Agent meldet (ab 0.81.0): Auf demselben Linux kann der große oder der
    /// kleine Agent laufen. Ohne bekannte Meldung entscheiden Betriebssystem und Architektur.
    /// </summary>
    public static string? RidOf(Data.AgentEntity agent) => RidOf(agent.OsPlatform, agent.Architecture, agent.AgentRid);
    public static string? RidOf(string osPlatform, string architecture, string? reported)
        => (FindPlatform(reported) ?? FindPlatform((osPlatform switch { "windows" => "win", "macos" => "osx", var os => os }) + "-" + architecture))?.Rid;

    /// <summary>Alle Plattformen zusammen, ohne die Dateien zu lesen.</summary>
    public long SizeOf(string? directory = null) => Contents.Select(p => new FileInfo(System.IO.Path.Combine(directory ?? Directory, p.FileName))).Where(f => f.Exists).Sum(f => f.Length);

    /// <summary>Liefert das Paket für eine Plattform oder null, wenn es auf dem Server fehlt.</summary>
    /// <param name="directory">Ordner eines hochgeladenen Pakets, sonst das Paket aus dem Image.</param>
    public AgentPackage? Find(AgentPlatform platform, string? directory = null)
    {
        // Der Dateiname kommt ausschließlich aus der festen Plattformliste, nie aus der Anfrage.
        var path = System.IO.Path.Combine(directory ?? Directory, platform.FileName);
        var info = new FileInfo(path);
        if (!info.Exists) return null;

        var stamp = info.LastWriteTimeUtc;
        var cached = _hashes.GetValueOrDefault(path);
        if (cached.Hash is null || cached.Stamp != stamp || cached.Size != info.Length)
        {
            using var stream = info.OpenRead();
            cached = (stamp, info.Length, Convert.ToHexStringLower(SHA256.HashData(stream)));
            _hashes[path] = cached;
        }
        return new AgentPackage(platform, path, info.Length, stamp, cached.Hash);
    }
}
