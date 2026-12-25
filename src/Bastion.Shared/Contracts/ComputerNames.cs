namespace Bastion.Shared.Contracts;

/// <summary>Regeln für „Computername ändern“ (ab 0.78.0). Server und Agent prüfen beide, denn der Server kennt nur das letzte Inventar.</summary>
public static class ComputerNames
{
    /// <param name="Blocks">Dann geht es gar nicht, sonst ist es eine Warnung.</param>
    public sealed record Risk(string Text, bool Blocks);

    public static int MaxLength(bool windows) => windows ? 15 : 63;

    /// <summary>Was am Namen nicht stimmt, null = in Ordnung. Nur Zeichen, die überall funktionieren, auch im DNS.</summary>
    public static string? Problem(string? name, bool windows)
    {
        if (string.IsNullOrEmpty(name)) return "Bitte einen Namen eingeben.";
        if (name.Length > MaxLength(windows)) return $"Der Name darf höchstens {MaxLength(windows)} Zeichen haben.";
        if (!name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) return "Erlaubt sind nur Buchstaben ohne Umlaute, Ziffern und Bindestriche.";
        if (name[0] == '-' || name[^1] == '-') return "Der Name darf nicht mit einem Bindestrich beginnen oder enden.";
        return name.All(char.IsAsciiDigit) ? "Der Name darf nicht nur aus Ziffern bestehen." : null;
    }

    /// <summary>Anfang des Dienstnamens und was das Umbenennen dort anrichtet.</summary>
    private static readonly (string Service, bool Blocks, string Text)[] Services =
    [
        ("NTDS", true, "Domänencontroller lassen sich so nicht umbenennen, sonst finden sich die übrigen Server und Geräte der Domäne nicht mehr zurecht."),
        ("CertSvc", true, "Hier läuft eine Zertifizierungsstelle. Der Name steckt in jedem ausgestellten Zertifikat, Windows verbietet das Umbenennen."),
        ("ClusSvc", true, "Das Gerät gehört zu einem Failovercluster. Vor dem Umbenennen muss es dort heraus."),
        ("MSExchange", true, "Ein Server mit Exchange lässt sich nicht umbenennen, ohne Exchange neu zu installieren."),
        ("pve-cluster", true, "Bei Proxmox VE hängen VMs, Container und Cluster am Namen des Knotens. Bitte nach der Anleitung von Proxmox umbenennen."),
        ("MSSQL", false, "SQL Server: Anwendungen verbinden sich über den Computernamen. Danach muss auch der Servername in SQL geändert werden (sp_dropserver und sp_addserver)."),
        ("Tssdis", false, "Remotedesktop-Verbindungsbroker: Die Bereitstellung kennt den Server nur unter dem alten Namen."),
        ("WsusService", false, "WSUS: Geräte suchen ihre Updates unter dem alten Namen, bis die Richtlinie angepasst ist."),
        ("VeeamBackupSvc", false, "Veeam Backup & Replication: Danach sind Schritte aus der Anleitung von Veeam nötig."),
        ("ADSync", false, "Entra Connect: Die Synchronisierung ist mit dem alten Namen eingerichtet."),
        ("W3SVC", false, "Webserver (IIS): Adressen und Zertifikate können den alten Namen enthalten."),
        ("vmms", false, "Hyper-V: Livemigration, Replikation und Verknüpfungen im Hyper-V-Manager nutzen den alten Namen."),
        ("DHCPServer", false, "DHCP-Server: In der Domäne ist er unter dem alten Namen autorisiert."),
    ];

    /// <summary>Hinweise nach den Diensten des Geräts, was es verhindert zuerst.</summary>
    /// <param name="services">Nur eingeschaltete.</param>
    public static IReadOnlyList<Risk> Of(IEnumerable<string> services)
    {
        var all = services.ToList();
        return [.. Services.Where(r => all.Any(s => r.Service is "MSSQL" or "MSExchange" ? s.StartsWith(r.Service, StringComparison.OrdinalIgnoreCase) : s.Split('.')[0].Equals(r.Service, StringComparison.OrdinalIgnoreCase)))
            .Select(r => new Risk(r.Text, r.Blocks)).OrderByDescending(r => r.Blocks)];
    }

    public static IReadOnlyList<string> Blocking { get; } = [.. Services.Where(s => s.Blocks).Select(s => s.Service)];
}
