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

public sealed record ChatMessageDto(long Id, string Kind, string Author, string Text, DateTimeOffset AtUtc);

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
public sealed record ChatConfigDto(bool Enabled, bool SelfWrite, string Provider, string Company, string Color, string? Logo, IReadOnlyList<ChatRoomDto> Rooms);

/// <summary>Nachrichten einer Unterhaltung, älteste zuerst.</summary>
public sealed record ChatPageDto(ChatRoomDto Room, IReadOnlyList<ChatMessageDto> Messages);

/// <param name="Error">denied, offline, wait oder leer.</param>
public sealed record ChatWriteResult(bool Ok, string? Error = null, ChatPageDto? Page = null);

/// <summary>Jemand, mit dem man an diesem Gerät schreiben kann.</summary>
/// <param name="State">active, locked oder disconnected.</param>
public sealed record ChatPersonDto(string Account, string Name, string State);
