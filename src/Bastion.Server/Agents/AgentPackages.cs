using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Agents;

public enum AgentOs { Windows, Linux, MacOs }

/// <summary>Eine Zielplattform des Agents, z. B. linux-x64.</summary>
public sealed record AgentPlatform(string Rid, AgentOs Os, string Name, string Architecture)
{
    public bool IsWindows => Os == AgentOs.Windows;
    public string FileName => $"bastion-agent-{Rid}{(IsWindows ? ".zip" : ".tar.gz")}";
    public string ContentType => IsWindows ? "application/zip" : "application/gzip";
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
    ];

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

    /// <summary>Runtime-ID eines Geräts laut Inventar.</summary>
    public static string? RidOf(Data.AgentEntity agent) => RidOf(agent.OsPlatform, agent.Architecture);
    public static string? RidOf(string osPlatform, string architecture)
        => FindPlatform((osPlatform switch { "windows" => "win", "macos" => "osx", var os => os }) + "-" + architecture)?.Rid;

    /// <summary>Alle Plattformen zusammen, ohne die Dateien zu lesen.</summary>
    public long SizeOf(string? directory = null) => Platforms.Select(p => new FileInfo(System.IO.Path.Combine(directory ?? Directory, p.FileName))).Where(f => f.Exists).Sum(f => f.Length);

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
