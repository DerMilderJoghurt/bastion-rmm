using System.Globalization;
using System.Text;

namespace Bastion.Shared.Contracts;

/// <summary>Wer eine Nachricht geschrieben hat (ab 0.70.0).</summary>
public static class ChatKinds { public const string User = "user", Staff = "staff", Auto = "auto"; }

public static class ChatLimits
{
    public const int Text = 2000, Account = 200, Name = 100, Page = 100;

    /// <summary>Nachricht ohne Steuerzeichen und Leerraum am Rand; null = nichts übrig oder zu lang.</summary>
    public static string? Clean(string? text)
    {
        if (text is null || text.Length > Text * 2) return null;
        var clean = string.Concat(text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\t', ' ').Where(c => c == '\n' || !char.IsControl(c))).Trim();
        return clean.Length is 0 or > Text ? null : clean;
    }
}

/// <summary>Datei im Chat (ab 0.70.1). Der Name steht zugleich im Text der Nachricht, so sieht ihn auch ein Agent, der noch keine Dateien kennt.</summary>
/// <param name="Image">Rasterbild, von dem eine Vorschau möglich ist.</param>
public sealed record ChatFileDto(Guid Id, string Name, long Size, bool Image);

/// <summary>Namen und Wege von Dateien im Chat.</summary>
public static class ChatFiles
{
    public const int MaxName = 120;
    /// <summary>Hochladen (POST, Inhalt = Datei) und abholen (GET, dazu die Kennung), beides für angemeldete Agents.</summary>
    public const string AgentPath = "/api/agent/chat/file";

    private static readonly string[] Reserved = ["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(1, 9).SelectMany(n => new[] { $"COM{n}", $"LPT{n}" })];

    /// <summary>
    /// Ein Name, der auf jedem System nur eine Datei in dem Ordner bezeichnet, in dem sie landet. Zeichen, die die Leserichtung ändern, fallen weg:
    /// Mit ihnen sähe „gpj.exe“ aus wie ein Bild.
    /// </summary>
    public static string CleanName(string? name)
    {
        var last = (name ?? "").Split('/', '\\')[^1].Normalize();
        var clean = string.Concat(last.EnumerateRunes().Where(r => !Rune.IsControl(r) && r.Value != 0xFFFD
                && Rune.GetUnicodeCategory(r) is not (UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned))
            .Select(r => "<>:\"|?*".Contains(r.ToString(), StringComparison.Ordinal) ? "_" : r.ToString())).Trim(' ', '.');
        if (clean.Length > MaxName)
        {
            var ending = Path.GetExtension(clean);
            if (ending.Length > 20) ending = "";
            var keep = MaxName - ending.Length;
            if (char.IsHighSurrogate(clean[keep - 1])) keep--;
            clean = clean[..keep].TrimEnd(' ', '.') + ending;
        }
        if (clean.Length == 0) return "Datei";
        return Reserved.Contains(clean.Split('.')[0].TrimEnd(), StringComparer.OrdinalIgnoreCase) ? "_" + clean : clean;
    }
}

public sealed record ChatMessageDto(long Id, string Kind, string Author, string Text, DateTimeOffset AtUtc, ChatFileDto? File = null);

/// <summary>Wer in einer Unterhaltung gerade schreibt (ab 0.70.1). Nur der Zustand, nie der Text. Leer = niemand mehr.</summary>
public sealed record ChatTypingDto(string Account, IReadOnlyList<string> Names);

/// <summary>Stand einer Unterhaltung, ohne Inhalt. Nummern gehören zu Nachrichten, alles bis dahin ist gelesen.</summary>
/// <param name="LastStaffId">Letzte Nachricht an den Benutzer, ohne automatische Antworten.</param>
/// <param name="ReadId">Bis hier hat der Benutzer gelesen.</param>
/// <param name="StaffReadId">Bis hier haben die Techniker gelesen.</param>
/// <param name="CanAnswer">Ein Techniker hat die Unterhaltung begonnen oder beantwortet, der Benutzer darf dann auch ohne eigenes Recht schreiben.</param>
public sealed record ChatRoomDto(string Account, long LastId, long LastStaffId, long ReadId, long StaffReadId, bool CanAnswer);

/// <summary>Was an diesem Gerät gilt, dazu alle Unterhaltungen. Kommt nach jedem Inventar und bei jeder Änderung.</summary>
/// <param name="SelfWrite">Benutzer dürfen von sich aus schreiben, dafür muss auch das Agent-Fenster eingeschaltet sein.</param>
/// <param name="Provider">Name der Firma, die das Gerät betreut.</param>
/// <param name="Company">Kunde, dessen Name, Farbe und Logo das Fenster zeigt.</param>
/// <param name="FileMb">So groß darf eine Datei des Benutzers sein, 0 = er darf keine schicken (ab 0.70.1).</param>
public sealed record ChatConfigDto(bool Enabled, bool SelfWrite, string Provider, string Company, string Color, string? Logo, IReadOnlyList<ChatRoomDto> Rooms, int FileMb = 0);

/// <summary>Nachrichten einer Unterhaltung, älteste zuerst.</summary>
public sealed record ChatPageDto(ChatRoomDto Room, IReadOnlyList<ChatMessageDto> Messages);

/// <param name="Error">denied, offline, wait oder leer.</param>
public sealed record ChatWriteResult(bool Ok, string? Error = null, ChatPageDto? Page = null);

/// <summary>Jemand, mit dem man an diesem Gerät schreiben kann.</summary>
/// <param name="State">active, locked oder disconnected.</param>
public sealed record ChatPersonDto(string Account, string Name, string State);
