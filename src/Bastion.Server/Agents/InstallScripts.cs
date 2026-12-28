using System.Text;

namespace Bastion.Server.Agents;

/// <summary>
/// Installations-Skripte für den Dialog „Agent installieren“. Seit 0.70.1 sind es dieselben wie in packaging/ und damit in jedem Agent-Paket.
/// Der Server trägt nur Adresse und Token ein. Welche Pakete es gerade gibt, fragt das Skript über die Liste ab, ein gespeichertes Skript veraltet also nicht.
/// </summary>
public static class InstallScripts
{
    /// <summary>Ein Paket, das das Skript laden darf: Architektur (x64, arm64) oder beim kleinen Agent die Kennung, Download-Adresse, SHA-256.</summary>
    public sealed record Package(string Arch, string Url, string Sha256);

    /// <summary>Befehl für die Konsole und für Läufe ohne Benutzer, jeweils auch so, dass er einen vorhandenen Agent neu installiert.</summary>
    public sealed record Commands(string Plain, string Force, string Quiet, string QuietForce, string Start, string StartForce);

    public static string FileExtension(string os) => os == "windows" ? "ps1" : "sh";
    public static string FileName(string os) => "bastion-install." + FileExtension(os);

    public static Commands For(string os, string scriptUrl)
    {
        if (os == Customers.InstallTokens.Small)
        {
            // Eine saubere Ausgabe an sh geht nur, wenn das Laden klappt. Sonst liest sh nichts und tut nichts.
            const string temp = "f=$(mktemp /tmp/bastion-install.XXXXXX)";
            string Run(string option) => $"sh -c {InstallCommands.Sh($"{temp} && {InstallCommands.Load(scriptUrl)} > \"$f\" && sh \"$f\"{option}; r=$?; rm -f \"$f\"; exit $r")}";
            var plain = InstallCommands.Piped(scriptUrl);
            return new(plain, InstallCommands.Piped(scriptUrl, " -s -- --force"), Run(""), Run(" --force"), $"sh ./{FileName(os)}", $"sh ./{FileName(os)} --force");
        }
        if (os != "windows")
        {
            var url = InstallCommands.Sh(scriptUrl);
            // Über eine Pipe ginge der Fehler verloren, wenn schon das Laden scheitert.
            var file = $"f=$(mktemp) && curl -fsSL {url} -o \"$f\" && sudo sh \"$f\"";
            return new($"curl -fsSL {url} | sudo sh", $"curl -fsSL {url} | sudo sh -s -- --force", file, file + " --force", $"sudo sh ./{FileName(os)}", $"sudo sh ./{FileName(os)} --force");
        }
        // TLS 1.2 für ältere Windows-Versionen und die Windows-Anmeldung am Firmen-Proxy
        const string prepare = "[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor 3072; [Net.WebRequest]::DefaultWebProxy.Credentials = [Net.CredentialCache]::DefaultNetworkCredentials; ";
        var load = $"iwr -useb {InstallCommands.Ps(scriptUrl)}";
        // Ohne ein einziges Dollarzeichen: Fügt jemand den Befehl in eine PowerShell ein, setzte die sonst ihre eigenen Variablen ein.
        string Quiet(string option) => $"powershell.exe -NoProfile -ExecutionPolicy Bypass -Command \"{prepare}try {{ Set-Variable s ({load}).Content }} catch {{ Write-Host (Get-Variable _ -ValueOnly); exit 4 }}; & ([scriptblock]::Create((Get-Variable s -ValueOnly))){option}; exit (Get-Variable LASTEXITCODE -ValueOnly)\"";
        var start = $"powershell -ExecutionPolicy Bypass -File .\\{FileName(os)}";
        return new($"{prepare}{load} | iex", $"{prepare}& ([scriptblock]::Create(({load}).Content)) -Force", Quiet(""), Quiet(" -Force"), start, start + " -Force");
    }

    /// <summary>Text ohne BOM, damit ihn PowerShell aus dem Netz ausführen kann.</summary>
    /// <param name="scriptUrl">Adresse des Skripts ohne Endung.</param>
    /// <param name="own">„Das ist mein Computer“: Der Agent trägt sich nach der Installation bei dem ein, der das Token angelegt hat.</param>
    public static string Build(string os, string label, DateTimeOffset expiresUtc, string scriptUrl, string serverUrl, string token, string thumbprint, bool own = false)
    {
        var windows = os == "windows";
        using var stream = typeof(InstallScripts).Assembly.GetManifestResourceStream(os switch { "windows" => "install-windows", Customers.InstallTokens.Small => "install-small", _ => "install-unix" }) ?? throw new InvalidOperationException($"Das Skript für {os} fehlt.");
        using var reader = new StreamReader(stream);
        var script = new StringBuilder(reader.ReadToEnd());
        void Fill(string name, string value)
        {
            var (empty, filled) = windows ? ($"[string] ${name} = '',", $"[string] ${name} = {InstallCommands.Ps(value)},") : ($"\n{name}=''\n", $"\n{name}={InstallCommands.Sh(value)}\n");
            var before = script.Length;
            script.Replace(empty, filled);
            if (value.Length > 0 && script.Length == before) throw new InvalidOperationException($"Im Skript für {os} fehlt der Platz für {name}.");
        }
        Fill(windows ? "ServerUrl" : "server", serverUrl);
        Fill(windows ? "EnrollmentToken" : "token", token);
        Fill(windows ? "ServerCertificateThumbprint" : "thumbprint", thumbprint);
        Fill(windows ? "Source" : "source", scriptUrl);
        if (own) Fill(windows ? "OwnComputer" : "own", "1");
        var head = $"# Bastion RMM: Agent-Installation für {label.ReplaceLineEndings(" ")}\n{Validity(expiresUtc)}\n";
        // „#!/bin/sh“ bleibt die erste Zeile.
        return script.Insert(windows ? 0 : script.ToString().IndexOf('\n') + 1, head).ToString();
    }

    /// <summary>Antwort auf die Frage des Skripts nach Paketen: in der ersten Zeile der Stand des Tokens, danach je Zeile „Architektur Adresse Prüfsumme“.</summary>
    public static string List(string status, IEnumerable<Package> packages)
        => status + "\n" + (status == "active" ? string.Concat(packages.Select(p => $"{p.Arch} {p.Url} {p.Sha256.ToLowerInvariant()}\n")) : "");

    private static string Validity(DateTimeOffset expiresUtc) => expiresUtc.Year >= 9999
        ? "# Das Token in diesem Skript gilt unbegrenzt, bis es widerrufen wird. Nicht weitergeben."
        : $"# Das Token in diesem Skript gilt bis {expiresUtc:yyyy-MM-dd HH:mm} UTC. Nicht weitergeben.";
}
