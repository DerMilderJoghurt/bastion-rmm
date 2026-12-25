namespace Bastion.Server.Agents;

/// <summary>Baut die Einzeiler, mit denen ein Admin den Agent auf einem Gerät installiert.</summary>
public static class InstallCommands
{
    /// <param name="downloadUrl">Vollständige Download-URL inkl. zeitlich begrenztem Token.</param>
    /// <param name="serverUrl">Adresse, unter der der Agent den Server erreicht.</param>
    /// <param name="enrollmentToken">Token für die Registrierung.</param>
    /// <param name="thumbprint">SHA-256-Fingerabdruck bei selbstsigniertem Zertifikat, sonst leer.</param>
    public static string Build(AgentOs os, string downloadUrl, string serverUrl, string enrollmentToken, string thumbprint)
        => os == AgentOs.Windows
            ? PowerShell(downloadUrl, serverUrl, enrollmentToken, thumbprint)
            : Shell(downloadUrl, serverUrl, enrollmentToken, thumbprint);

    /// <summary>Für eine PowerShell, die als Administrator läuft (Windows PowerShell 5.1 oder PowerShell 7).</summary>
    private static string PowerShell(string downloadUrl, string serverUrl, string token, string thumbprint)
    {
        var args = $"-ServerUrl {Ps(serverUrl)} -EnrollmentToken {Ps(token)}";
        if (!string.IsNullOrEmpty(thumbprint))
            args += $" -ServerCertificateThumbprint {Ps(thumbprint)}";

        return string.Join("; ",
            "$ProgressPreference = 'SilentlyContinue'",
            "[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12",
            "$d = Join-Path $env:TEMP 'bastion-agent'",
            $"Invoke-WebRequest -UseBasicParsing -Uri {Ps(downloadUrl)} -OutFile \"$d.zip\"",
            "Expand-Archive -Path \"$d.zip\" -DestinationPath $d -Force",
            $"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"$d\\install.ps1\" {args}");
    }

    /// <summary>Für Linux und macOS (sh, curl, tar), als normaler Benutzer mit sudo-Recht.</summary>
    private static string Shell(string downloadUrl, string serverUrl, string token, string thumbprint)
    {
        var args = $"{Sh(serverUrl)} {Sh(token)}";
        if (!string.IsNullOrEmpty(thumbprint))
            args += $" {Sh(thumbprint)}";

        return $"d=$(mktemp -d) && curl -fsSL {Sh(downloadUrl)} | tar -xzf - -C \"$d\" && sudo \"$d/install.sh\" {args}";
    }

    // Jedes dieser Systeme bringt etwas anderes zum Herunterladen mit: OPNsense curl oder fetch, OpenWrt wget, ein NAS meist curl.
    /// <summary>Befehl für sh, der eine Adresse auf die Standardausgabe schreibt, mit dem Programm, das es dort gibt.</summary>
    internal static string Load(string url)
        => $"u={(url.All(c => char.IsAsciiLetterOrDigit(c) || c is ':' or '/' or '.' or '-' or '_') ? url : Sh(url))}; if command -v curl >/dev/null; then curl -fsSL \"$u\"; elif command -v fetch >/dev/null; then fetch -qo - \"$u\"; else wget -qO - \"$u\"; fi";

    /// <summary>Lädt ein Skript und führt es aus. Der Rahmen „sh -c“ ist nötig, weil root auf OPNsense und FreeBSD mit csh arbeitet.</summary>
    internal static string Piped(string url, string options = "") => $"sh -c {Sh($"{{ {Load(url)}; }} | sh{options}")}";

    /// <summary>
    /// PowerShell-String in einfachen Anführungszeichen: nichts wird ersetzt. PowerShell wertet auch
    /// typografische Apostrophe als Anführungszeichen, deshalb werden alle verdoppelt.
    /// </summary>
    internal static string Ps(string value)
    {
        var sb = new System.Text.StringBuilder("'");
        foreach (var c in value)
        {
            if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B') sb.Append(c);
            sb.Append(c);
        }
        return sb.Append('\'').ToString();
    }

    /// <summary>sh-String in einfachen Anführungszeichen: ' wird als '\'' geschrieben.</summary>
    internal static string Sh(string value) => "'" + value.Replace("'", "'\\''") + "'";
}
