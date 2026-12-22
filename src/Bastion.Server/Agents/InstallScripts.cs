using System.Text;

namespace Bastion.Server.Agents;

/// <summary>
/// Installations-Skripte für den Dialog „Agent installieren“. Ein Skript lädt das passende Agent-Paket,
/// prüft dessen SHA-256, registriert den Agent mit dem eingebackenen Token und richtet den Dienst ein.
/// </summary>
public static class InstallScripts
{
    /// <summary>Ein Paket, das das Skript laden darf: Architektur (x64, arm64), Download-Adresse, SHA-256.</summary>
    public sealed record Package(string Arch, string Url, string Sha256);

    public static string FileExtension(string os) => os == "windows" ? "ps1" : "sh";
    public static string FileName(string os) => "bastion-install." + FileExtension(os);

    /// <summary>Einzeiler zum Einfügen in eine Konsole auf dem Gerät.</summary>
    public static string OneLiner(string os, string scriptUrl)
        => os == "windows"
            ? $"[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor 3072; iwr -useb {InstallCommands.Ps(scriptUrl)} | iex"
            : $"curl -fsSL {InstallCommands.Sh(scriptUrl)} | sudo sh";

    /// <summary>Startbefehl für das heruntergeladene Skript (im Download-Ordner ausführen).</summary>
    public static string StartCommand(string os)
        => os == "windows" ? $"powershell -ExecutionPolicy Bypass -File .\\{FileName(os)}" : $"sudo sh ./{FileName(os)}";

    public static string Build(string os, string label, DateTimeOffset expiresUtc, string scriptUrl, string serverUrl, string token,
        string thumbprint, IReadOnlyList<Package> packages)
        => os == "windows"
            ? PowerShell(label, expiresUtc, scriptUrl, serverUrl, token, thumbprint, packages)
            : Shell(os, label, expiresUtc, serverUrl, token, thumbprint, packages);

    private static string Validity(DateTimeOffset expiresUtc) => expiresUtc.Year >= 9999
        ? "# Das Token in diesem Skript gilt unbegrenzt, bis es widerrufen wird. Nicht weitergeben."
        : $"# Das Token in diesem Skript gilt bis {expiresUtc:yyyy-MM-dd HH:mm} UTC. Nicht weitergeben.";

    private static string Comment(string label) => label.Replace('\r', ' ').Replace('\n', ' ');

    private static string PowerShell(string label, DateTimeOffset expiresUtc, string scriptUrl, string serverUrl, string token,
        string thumbprint, IReadOnlyList<Package> packages)
    {
        var ps = InstallCommands.Ps;
        var sb = new StringBuilder();
        sb.AppendLine($"# Bastion RMM: Agent-Installation für {Comment(label)}");
        sb.AppendLine(Validity(expiresUtc));
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        sb.AppendLine("$ProgressPreference = 'SilentlyContinue'");
        sb.AppendLine("[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12");
        sb.AppendLine($"$bastionScript = {ps(scriptUrl)}");
        sb.AppendLine("$bastionAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)");
        sb.AppendLine("if (-not $bastionAdmin) {");
        sb.AppendLine("    # Ohne Administratorrechte: per Benutzerkontensteuerung erhöht neu starten und das Skript erneut von der Adresse laden.");
        sb.AppendLine("    Write-Host 'Administratorrechte fehlen. Die Installation startet erhöht in einem neuen Fenster.'");
        sb.AppendLine("    $bastionCmd = \"[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor 3072; iwr -useb '$bastionScript' | iex\"");
        sb.AppendLine("    Start-Process powershell.exe -Verb RunAs -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-NoExit', '-Command', $bastionCmd)");
        sb.AppendLine("    return");
        sb.AppendLine("}");
        sb.AppendLine("$bastionPackages = @{");
        foreach (var p in packages) sb.AppendLine($"    {ps(p.Arch)} = @({ps(p.Url)}, {ps(p.Sha256)})");
        sb.AppendLine("}");
        sb.AppendLine("$bastionArch = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64' -and $bastionPackages.ContainsKey('arm64')) { 'arm64' } else { 'x64' }");
        sb.AppendLine("if (-not $bastionPackages.ContainsKey($bastionArch)) { throw 'Für dieses Gerät liegt kein Agent-Paket auf dem Server.' }");
        sb.AppendLine("$bastionDir = Join-Path $env:TEMP ('bastion-agent-' + [guid]::NewGuid().ToString('N'))");
        sb.AppendLine("New-Item -ItemType Directory -Path $bastionDir | Out-Null");
        sb.AppendLine("try {");
        sb.AppendLine("    Write-Host \"Lade den Agent ($bastionArch) ...\"");
        sb.AppendLine("    Invoke-WebRequest -UseBasicParsing -Uri $bastionPackages[$bastionArch][0] -OutFile \"$bastionDir\\agent.zip\"");
        sb.AppendLine("    $bastionHash = (Get-FileHash -Algorithm SHA256 -Path \"$bastionDir\\agent.zip\").Hash");
        sb.AppendLine("    if ($bastionHash -ne $bastionPackages[$bastionArch][1]) { throw 'Die Prüfsumme des Agent-Pakets stimmt nicht. Abbruch.' }");
        sb.AppendLine("    Expand-Archive -Path \"$bastionDir\\agent.zip\" -DestinationPath \"$bastionDir\\agent\" -Force");
        var args = $"-ServerUrl {ps(serverUrl)} -EnrollmentToken {ps(token)}";
        if (!string.IsNullOrEmpty(thumbprint)) args += $" -ServerCertificateThumbprint {ps(thumbprint)}";
        sb.AppendLine($"    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"$bastionDir\\agent\\install.ps1\" {args}");
        sb.AppendLine("    if ($LASTEXITCODE -ne 0) { throw \"Die Installation ist fehlgeschlagen (Code $LASTEXITCODE).\" }");
        sb.AppendLine("    Write-Host 'Fertig. Das Gerät erscheint in wenigen Sekunden in der Konsole.'");
        sb.AppendLine("}");
        sb.AppendLine("finally { Remove-Item -Recurse -Force -Path $bastionDir -ErrorAction SilentlyContinue }");
        return sb.ToString();
    }

    private static string Shell(string os, string label, DateTimeOffset expiresUtc, string serverUrl, string token, string thumbprint,
        IReadOnlyList<Package> packages)
    {
        var sh = InstallCommands.Sh;
        var sb = new StringBuilder();
        sb.AppendLine("#!/bin/sh");
        sb.AppendLine($"# Bastion RMM: Agent-Installation für {Comment(label)}");
        sb.AppendLine(Validity(expiresUtc));
        sb.AppendLine("set -eu");
        sb.AppendLine("if [ \"$(id -u)\" -ne 0 ]; then echo 'Bitte mit sudo ausführen.' >&2; exit 1; fi");
        sb.AppendLine("case \"$(uname -m)\" in");
        sb.AppendLine("    x86_64|amd64) arch=x64 ;;");
        sb.AppendLine("    aarch64|arm64) arch=arm64 ;;");
        sb.AppendLine("    *) echo \"Nicht unterstützte Architektur: $(uname -m)\" >&2; exit 1 ;;");
        sb.AppendLine("esac");
        sb.AppendLine("url=''; sum=''");
        foreach (var p in packages)
            sb.AppendLine($"if [ \"$arch\" = {sh(p.Arch)} ]; then url={sh(p.Url)}; sum={sh(p.Sha256.ToLowerInvariant())}; fi");
        sb.AppendLine("if [ -z \"$url\" ]; then echo \"Für $arch liegt kein Agent-Paket auf dem Server.\" >&2; exit 1; fi");
        sb.AppendLine("dir=$(mktemp -d)");
        sb.AppendLine("trap 'rm -rf \"$dir\"' EXIT");
        sb.AppendLine("echo \"Lade den Agent ($arch) ...\"");
        sb.AppendLine("curl -fsSL -o \"$dir/agent.tar.gz\" \"$url\"");
        sb.AppendLine(os == "macos"
            ? "actual=$(shasum -a 256 \"$dir/agent.tar.gz\" | cut -d ' ' -f 1)"
            : "actual=$(sha256sum \"$dir/agent.tar.gz\" | cut -d ' ' -f 1)");
        sb.AppendLine("if [ \"$actual\" != \"$sum\" ]; then echo 'Die Prüfsumme des Agent-Pakets stimmt nicht. Abbruch.' >&2; exit 1; fi");
        sb.AppendLine("mkdir \"$dir/agent\" && tar -xzf \"$dir/agent.tar.gz\" -C \"$dir/agent\"");
        var args = $"{sh(serverUrl)} {sh(token)}";
        if (!string.IsNullOrEmpty(thumbprint)) args += $" {sh(thumbprint)}";
        sb.AppendLine($"sh \"$dir/agent/install.sh\" {args}");
        sb.AppendLine("echo 'Fertig. Das Gerät erscheint in wenigen Sekunden in der Konsole.'");
        return sb.ToString();
    }
}
