namespace Bastion.Shared.Contracts;

/// <summary>Standardprogramme ändern (ab 0.79.0): über die Zuordnungsdatei, die Microsoft dafür vorsieht. Den Schutz der Auswahl eines Benutzers umgeht Bastion nicht.</summary>
public static class DefaultApps
{
    public const string Area = "sys.defaults";
    /// <summary>Art, Titel und welche Endungen und Adressen zusammen umgestellt werden.</summary>
    public static readonly IReadOnlyList<(string Key, string Title, string[] Identifiers)> Types =
    [
        ("https", "Webseiten", ["http", "https", ".htm", ".html"]), ("mailto", "E-Mail-Links", ["mailto"]), (".pdf", "PDF-Dateien", [".pdf"]), (".jpg", "Bilder (JPG)", [".jpg", ".jpeg", ".png"]),
        (".docx", "Word-Dokumente", [".docx", ".doc"]), (".xlsx", "Excel-Tabellen", [".xlsx", ".xls"]), (".zip", "ZIP-Archive", [".zip"]), (".mp4", "Videos (MP4)", [".mp4"]), (".txt", "Textdateien", [".txt"]),
    ];

    public static string? Error(DefaultAppsOrder order)
        => order.Choices is null ? "Der Auftrag ist unvollständig." : order.Choices.Any(c => !Types.Any(t => t.Key == c.Key) || c.Value is not { Length: > 0 and <= 200 }) ? "Diese Auswahl kennt Bastion nicht." : null;
}

/// <param name="Choices">Art → Programm, wie es sich bei Windows angemeldet hat. Leer = Vorgabe entfernen.</param>
/// <param name="Once">Nur einmal setzen, danach darf jeder selbst wechseln (ab Windows 11 22H2).</param>
public sealed record DefaultAppsOrder(Dictionary<string, string>? Choices, bool Once);
public sealed record DefaultAppProgram(string Id, string Name);
public sealed record DefaultAppType(string Key, string Title, IReadOnlyList<DefaultAppProgram> Programs, string? Chosen);
/// <param name="Joined">In einer Domäne oder in Entra ID: Nur dann übernimmt Windows die Vorgabe auch für vorhandene Benutzer.</param>
/// <param name="Locked">Grund, warum es hier nicht geht.</param>
public sealed record DefaultAppsDto(IReadOnlyList<DefaultAppType> Types, bool Joined, bool CanOnce, bool Once, string? Locked);
