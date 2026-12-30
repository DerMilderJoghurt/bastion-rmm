namespace Bastion.Shared.Contracts;

/// <summary>Nachricht an die Benutzer eines Geräts (ab Agent 0.75.0). Geht als JSON mit <see cref="AgentActions.Notice"/> an den Agent, zurück kommen die Empfänger als Liste von <see cref="NoticeStateDto"/>.</summary>
/// <param name="Timeout">Sekunden bis zum automatischen Schließen, 0 = bleibt bis OK.</param>
/// <param name="Reply">Der Benutzer darf im Chat antworten.</param>
/// <param name="Accounts">Nur diese Konten, leer = alle Angemeldeten.</param>
/// <param name="Author">So nennt sich der Absender beim Benutzer.</param>
public sealed record NoticeDto(Guid Id, string Title, string Text, int Timeout, bool Reply, IReadOnlyList<string> Accounts, string Author, string Company, string Color, string? Logo, DateTimeOffset AtUtc, bool Urgent = false);

/// <summary>Was aus der Nachricht bei einem Benutzer geworden ist. Der Agent meldet jede Änderung und nach einer Unterbrechung alles, was der Server noch nicht weiß.</summary>
/// <param name="Account">Leer = kein einzelner Benutzer, sondern alle Terminals unter Linux.</param>
/// <param name="AtUtc">Seit wann das gilt.</param>
public sealed record NoticeStateDto(Guid Id, string Account, string Name, string State, DateTimeOffset AtUtc, DateTimeOffset? ShownUtc);

public static class NoticeStates
{
    /// <summary>Noch nicht zu sehen: Bildschirm gesperrt, Sitzung getrennt oder das Fenster startet gerade.</summary>
    public const string Waiting = "waiting";
    public const string Shown = "shown";
    /// <summary>Mit OK oder mit „Antworten“.</summary>
    public const string Confirmed = "confirmed";
    /// <summary>Die Zeit war um, bevor jemand OK geklickt hat.</summary>
    public const string Closed = "closed";
    /// <summary>Abgemeldet, ohne sie zu bestätigen oder zu sehen.</summary>
    public const string Missed = "missed";
    /// <summary>Gesendet, eine Bestätigung ist dort nicht möglich.</summary>
    public const string Sent = "sent";
    /// <summary>Kam nicht beim Gerät an. Nur am Server.</summary>
    public const string Failed = "failed";

    /// <summary>Es ändert sich nur vorwärts, auch wenn Meldungen in anderer Reihenfolge ankommen.</summary>
    public static int Rank(string state) => state switch { Waiting => 0, Shown => 1, Confirmed or Closed or Missed or Sent or Failed => 2, _ => -1 };
}

public static class NoticeLimits { public const int Title = 100, Text = 1000, Accounts = 500, Timeout = 86400; }
