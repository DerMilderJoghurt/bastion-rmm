namespace Bastion.Server.Vulnerabilities;

/// <summary>Seite des Herstellers zu einer Lücke oder ihrem Update (ab 0.70.0).</summary>
internal static class VulnLinks
{
    /// <summary>Hersteller, wie er vorn in der Zuordnung steht (mozilla:firefox).</summary>
    private static readonly Dictionary<string, string> Vendors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["7-zip"] = "https://www.7-zip.org/history.txt",
        ["adobe"] = "https://helpx.adobe.com/security.html",
        ["apple"] = "https://support.apple.com/100100",
        ["filezilla-project"] = "https://filezilla-project.org/versions.php",
        ["foxit"] = "https://www.foxit.com/support/security-bulletins.html",
        ["google"] = "https://chromereleases.googleblog.com/",
        ["keepass"] = "https://keepass.info/news/news_all.html",
        ["libreoffice"] = "https://www.libreoffice.org/about-us/security/security-advisories/",
        ["mozilla"] = "https://www.mozilla.org/security/advisories/",
        ["nodejs"] = "https://nodejs.org/en/blog/vulnerability",
        ["notepad-plus-plus"] = "https://notepad-plus-plus.org/downloads/",
        ["openssl"] = "https://openssl-library.org/news/vulnerabilities/",
        ["oracle"] = "https://www.oracle.com/security-alerts/",
        ["python"] = "https://www.python.org/downloads/",
        ["rarlab"] = "https://www.rarlab.com/rarnew.htm",
        ["videolan"] = "https://www.videolan.org/security/",
        ["winscp"] = "https://winscp.net/eng/docs/history",
        ["wireshark"] = "https://www.wireshark.org/security/",
    };

    /// <param name="match">Zuordnung des Programms, z. B. microsoft:.net.</param>
    /// <param name="feed">Schlüssel der Datenquelle, z. B. msrc oder debian:12.</param>
    public static string? Of(string cve, string? note, string match, string? feed, string platform)
    {
        if (note is { Length: > 2 } && note.StartsWith("KB", StringComparison.Ordinal) && note.AsSpan(2).IndexOfAnyExceptInRange('0', '9') < 0) return "https://support.microsoft.com/help/" + note[2..];
        switch (feed?.Split(':')[0])
        {
            case "msrc": return "https://msrc.microsoft.com/update-guide/vulnerability/" + cve;
            case "debian": return "https://security-tracker.debian.org/tracker/" + cve;
            case "ubuntu": return "https://ubuntu.com/security/" + cve;
            case "redhat" or "almalinux" or "rocky": return "https://access.redhat.com/security/cve/" + cve;
            case "opensuse": return "https://www.suse.com/security/cve/" + cve + ".html";
        }
        var vendor = match.Split(':')[0];
        return vendor == "microsoft" ? platform == "windows" ? "https://msrc.microsoft.com/update-guide/vulnerability/" + cve : null : Vendors.GetValueOrDefault(vendor);
    }
}
