using System.Text.RegularExpressions;

namespace Bastion.Server.Vulnerabilities;

/// <summary>Ordnet einem Gerät seine Datenquelle zu, z. B. „Debian GNU/Linux 13 (trixie)“ → debian:trixie.</summary>
public static partial class DistroFeeds
{
    [GeneratedRegex(@"\((\w+)\)")] private static partial Regex Codename();
    [GeneratedRegex(@"(\d+)(?:\.(\d+))?")] private static partial Regex Number();

    private static readonly Dictionary<string, string> Ubuntu = new()
    {
        ["18.04"] = "bionic", ["20.04"] = "focal", ["22.04"] = "jammy", ["24.04"] = "noble", ["25.10"] = "questing", ["26.04"] = "resolute",
    };
    private static readonly Dictionary<string, string> Debian = new() { ["11"] = "bullseye", ["12"] = "bookworm", ["13"] = "trixie", ["14"] = "forky" };

    public static string? Of(string platform, string description)
    {
        if (platform is "windows" or "macos") return platform;
        // Auch OPNsense und pfSense nehmen die Pakete von FreeBSD, dieselbe Liste gilt für alle.
        if (platform == "freebsd") return "freebsd";
        if (platform != "linux") return null;
        var name = description.Trim();
        var number = Number().Match(name);
        string major = number.Groups[1].Value, full = number.Groups[2].Success ? major + "." + number.Groups[2].Value : major;
        bool Is(string start) => name.StartsWith(start, StringComparison.OrdinalIgnoreCase);
        if (Is("Debian") || Is("Raspbian")) return (Codename().Match(name) is { Success: true } c ? c.Groups[1].Value.ToLowerInvariant() : Debian.GetValueOrDefault(major)) is { } d ? "debian:" + d : null;
        if (Is("Ubuntu")) return Ubuntu.TryGetValue(full, out var u) ? "ubuntu:" + u : null;
        if (Is("Linux Mint")) return major switch { "21" => "ubuntu:jammy", "22" => "ubuntu:noble", _ => null };
        if (major.Length == 0) return null;
        // „3.23_alpha…“ ist der Entwicklungszweig, für den gibt es keine eigene Liste.
        if (Is("Alpine Linux")) return full != major && !name.Contains('_') ? "alpine:" + full : null;
        return Is("AlmaLinux") ? "almalinux:" + major : Is("Rocky Linux") ? "rocky:" + major : Is("Red Hat Enterprise Linux") ? "redhat:" + major : Is("openSUSE Leap") ? "opensuse:" + full : null;
    }
}
