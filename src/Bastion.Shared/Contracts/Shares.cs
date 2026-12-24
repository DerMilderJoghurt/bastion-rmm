namespace Bastion.Shared.Contracts;

/// <summary>Wer in einem Ordner was darf (ab 0.79.0).</summary>
/// <param name="Id">Windows: SID. Linux: Benutzer „anna“ oder Gruppe „@buero“.</param>
/// <param name="Rights">read, change, full oder special = etwas anderes, das Bastion unverändert lässt.</param>
/// <param name="Inherited">Kommt vom übergeordneten Ordner.</param>
/// <param name="Everyone">Steht für alle oder sehr viele Benutzer, z. B. „Jeder“ oder „Benutzer“.</param>
/// <param name="Fixed">SYSTEM und Administratoren bleiben immer.</param>
public sealed record RightDto(string Id, string Name, string Kind, string Rights, bool Inherited = false, bool Everyone = false, bool Fixed = false, bool Deny = false);

/// <summary>Einzelheiten einer Freigabe oder eines Ordners, der eine werden soll (ab 0.79.0).</summary>
/// <param name="Exists">Der Ordner ist da.</param>
/// <param name="Locked">Warum sich die Freigabe nicht ändern lässt.</param>
/// <param name="Risk">Warnung zum Ordner, z. B. weil er ein ganzes Laufwerk ist.</param>
/// <param name="NoRights">Warum Bastion die Rechte dieses Ordners nicht ändert.</param>
/// <param name="ShareRights">Rechte der Freigabe selbst, null = gibt es hier nicht.</param>
/// <param name="Open">„Jeder“ hat an der Freigabe Vollzugriff.</param>
/// <param name="Inherit">Rechte kommen auch vom übergeordneten Ordner.</param>
/// <param name="Accounts">Vorschläge für Benutzer und Gruppen.</param>
public sealed record ShareDetailDto(string? Name, string? Path, string? Description, bool Hidden, bool Exists, string? Locked, string? Risk, string? NoRights,
    IReadOnlyList<RightDto>? ShareRights, bool Open, bool Inherit, IReadOnlyList<RightDto> Rights, IReadOnlyList<RightDto> Accounts, string? Hint = null);

/// <summary>Freigabe anlegen oder ändern (ab 0.79.0).</summary>
/// <param name="Old">Bisheriger Name, null = neu.</param>
/// <param name="Path">Beim Ändern der bisherige Ordner: Zeigt die Freigabe inzwischen woanders hin, ändert der Agent nichts.</param>
/// <param name="Create">Den Ordner anlegen, wenn es ihn nicht gibt.</param>
/// <param name="Open">Windows: Rechte der Freigabe auf „Jeder: Vollzugriff“ setzen, die eigentlichen Rechte stehen dann im Ordner.</param>
/// <param name="Rights">null = Rechte des Ordners bleiben, wie sie sind.</param>
public sealed record ShareOrder(string? Old, string Name, string Path, string? Description, bool Hidden, bool Create, bool Open, bool Inherit, IReadOnlyList<RightDto>? Rights);

/// <summary>Gesicherte Rechte eines Ordners oder eine gelöschte Freigabe (ab 0.79.0).</summary>
public sealed record ShareBackupDto(string Id, string What, string? Name, string Path, DateTimeOffset Utc, string By);

/// <summary>Regeln für Freigaben, für Agent und Tests gleich.</summary>
public static class ShareRules
{
    public const int MaxName = 80, MaxDescription = 256, MaxRights = 100;
    private const string Bad = "\"/\\[]:|<>+=;,*?";

    /// <summary>Legt Windows bzw. Samba selbst an.</summary>
    public static bool BuiltIn(string platform, string name)
        => platform == "windows"
            ? name.Length == 2 && name[1] == '$' && char.IsAsciiLetter(name[0]) || name.ToUpperInvariant() is "ADMIN$" or "IPC$" or "PRINT$" or "FAX$" or "SYSVOL" or "NETLOGON" or "PIPE" or "MAILSLOT"
            : name.ToLowerInvariant() is "global" or "homes" or "printers" or "print$" or "ipc$" or "sysvol" or "netlogon";

    /// <returns>null = in Ordnung.</returns>
    public static string? NameError(string platform, string name)
        => name.Length == 0 ? "Der Name fehlt."
            : name.Length > MaxName ? $"Der Name darf höchstens {MaxName} Zeichen haben."
            : name.Any(c => char.IsControl(c) || Bad.Contains(c)) ? $"Der Name darf keines dieser Zeichen enthalten: {string.Join(' ', Bad.ToCharArray())}"
            : name.Trim() != name || name is "." or ".." || name[0] == '%' ? "Dieser Name geht nicht."
            : BuiltIn(platform, name) ? "Diesen Namen verwendet das System selbst."
            : null;

    /// <summary>Ordner, die niemand aus Versehen freigeben sollte.</summary>
    /// <param name="Rights">Dort ändert Bastion auch keine Rechte, sonst startet das Gerät im Zweifel nicht mehr.</param>
    public static (string? Risk, bool Rights) Check(string platform, string path, string? systemDrive = null)
    {
        if (platform == "windows")
        {
            var p = path.Replace('/', '\\').TrimEnd('\\').ToUpperInvariant();
            var system = (systemDrive ?? "C:").TrimEnd('\\').ToUpperInvariant();
            if (p.Length == 2 && p[1] == ':') return ("Das ist ein ganzes Laufwerk. Jeder mit Zugriff sieht dann alles darauf, auch neue Ordner.", false);
            // Mit true zählt auch alles darunter.
            foreach (var (folder, deep, text) in new[]
                     {
                         (@"\WINDOWS", true, "Das ist ein Ordner von Windows."), (@"\BOOT", true, "Das ist ein Ordner von Windows."), (@"\RECOVERY", true, "Das ist ein Ordner von Windows."),
                         (@"\SYSTEM VOLUME INFORMATION", true, "Das ist ein Ordner von Windows."), (@"\$RECYCLE.BIN", true, "Das ist der Papierkorb."), (@"\PROGRAM FILES", true, "Hier liegen die installierten Programme."),
                         (@"\PROGRAM FILES (X86)", true, "Hier liegen die installierten Programme."), (@"\PROGRAMDATA", false, "Hier legen Programme ihre Daten und oft auch Zugangsdaten ab."),
                     })
                if (p == system + folder || deep && p.StartsWith(system + folder + "\\", StringComparison.Ordinal)) return ($"{text} Gib besser nur einen eigenen Ordner frei.", false);
            if (p == system + @"\USERS") return ("Hier liegen die Daten aller Benutzer dieses Geräts.", false);
            if (p.StartsWith(system + @"\USERS\", StringComparison.Ordinal) && p.Count(c => c == '\\') == 2) return ("Das ist der ganze Ordner eines Benutzers, mit allem, was er gespeichert hat.", false);
            return (null, true);
        }
        var u = path.TrimEnd('/');
        if (u.Length == 0) return ("Das ist das ganze System. Jeder mit Zugriff sieht dann alles darauf.", false);
        if (u is "/home" or "/Users" or "/root" or "/var/root") return ("Hier liegen die Daten der Benutzer dieses Geräts.", false);
        if (new[] { "/etc", "/bin", "/sbin", "/usr", "/lib", "/lib64", "/boot", "/dev", "/proc", "/sys", "/run", "/var", "/System", "/Library", "/Applications", "/private" }.Any(f => u == f || u.StartsWith(f + "/", StringComparison.Ordinal))
            && !u.StartsWith("/var/www/", StringComparison.Ordinal) && !u.StartsWith("/var/samba/", StringComparison.Ordinal) && !u.StartsWith("/var/lib/samba/", StringComparison.Ordinal))
            return ("Das ist ein Ordner des Systems. Gib besser nur einen eigenen Ordner frei.", false);
        return (null, true);
    }
}
