using Bastion.Shared.Contracts;

namespace Bastion.Server.RustDesk;

/// <summary>
/// Die RustDesk-Version, die Bastion verteilt. Die Agents laden sie direkt vom Hersteller und prüfen sie gegen die Prüfsummen hier.
/// Neue Version: Nummer, Größen und Prüfsummen aus den Dateien des Releases eintragen, ein neuer Agent ist dafür nicht nötig.
/// </summary>
public static class RustDeskPackages
{
    public const string Version = "1.5.5";
    /// <summary>Älteste Agent-Version, die RustDesk einrichten kann.</summary>
    public const string AgentMinVersion = "0.58.0";
    public const string DownloadPage = "https://github.com/rustdesk/rustdesk/releases/latest";

    private static readonly (string Arch, string Kind, string Suffix, long Size, string Sha256)[] Files =
    [
        ("x64", "exe", "x86_64.exe", 26389016, "24102101febd3cecd44a31b015c36221bb21bd5369a580435252b43353888cd9"),
        ("arm64", "exe", "aarch64.exe", 24368152, "3fd8478ef23f6f017ebdd96cb1f3914f63c3330b5ea608f0f8649b64f0568166"),
        ("x64", "deb", "x86_64.deb", 25697372, "351ad84e10042e061170287ef5332c9fd8d2c8a41596441ea1fefbc452f4f26f"),
        ("arm64", "deb", "aarch64.deb", 23932356, "3d9e5f106b7844a306f6b7041075c47510693b62b3aff3b37d69edb99e5d2520"),
        ("x64", "rpm", "0.x86_64.rpm", 34877326, "0173b9749837c4a8cd6cf76de70788702d190189fbbb14b88cdcaf9ab3a5ca0e"),
        ("arm64", "rpm", "0.aarch64.rpm", 34008852, "f2795deb6851b77a5df725252b938e71d3fed99d381772a8ddc0c56151acebb1"),
        ("x64", "suse", "0.x86_64-suse.rpm", 34877382, "03f6b2d30f81b32af8fa905f79f3d09551d3e93a0796ba6b93790a3034ce8c36"),
        ("arm64", "suse", "0.aarch64-suse.rpm", 34008918, "5b969c0ac5f5bb86e039df7a401b685a3d31a6eddfa07527b9749370ff9c1ede"),
        ("x64", "dmg", "x86_64.dmg", 38140478, "394f9951c073bc5c6e26a99fe91da84f97287fb4ba933f626bd1afeb90a0120c"),
        ("arm64", "dmg", "aarch64.dmg", 31416044, "9ba7e31579d205f8e45aa2701f476f0bd42800f816a98167adec51202c98eb0a"),
    ];

    /// <summary>Alle Dateien, die für das Gerät in Frage kommen. Welche Paketverwaltung es hat, weiß erst der Agent.</summary>
    public static IReadOnlyList<RustDeskPackage> For(string platform, string architecture)
    {
        string[] kinds = platform switch { "windows" => ["exe"], "macos" => ["dmg"], "linux" => ["deb", "rpm", "suse"], _ => [] };
        return Files.Where(f => f.Arch == architecture && kinds.Contains(f.Kind))
            .Select(f => new RustDeskPackage(f.Kind, $"https://github.com/rustdesk/rustdesk/releases/download/{Version}/rustdesk-{Version}-{f.Suffix}", f.Sha256, f.Size)).ToList();
    }
}
