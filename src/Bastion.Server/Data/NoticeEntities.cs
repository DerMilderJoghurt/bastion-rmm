namespace Bastion.Server.Data;

/// <summary>Nachricht eines Technikers an die Benutzer eines Geräts oder aller Geräte eines Kunden (ab 0.70.1).</summary>
public sealed class NoticeEntity
{
    public Guid Id { get; set; }
    /// <summary>Gesetzt, wenn sie an alle Geräte des Kunden ging.</summary>
    public Guid? CustomerId { get; set; }
    public Guid? UserId { get; set; }
    public string Author { get; set; } = "";
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>Sekunden bis zum Schließen, 0 = bis OK.</summary>
    public int Timeout { get; set; }
    /// <summary>Der Benutzer darf im Chat antworten.</summary>
    public bool Reply { get; set; }
    /// <summary>Geht auch auf, wenn der Benutzer „Bitte nicht stören“ gewählt hat.</summary>
    public bool Urgent { get; set; }
    public DateTimeOffset SentUtc { get; set; }
}

public sealed class NoticeRecipientEntity
{
    public long Id { get; set; }
    public Guid NoticeId { get; set; }
    public NoticeEntity? Notice { get; set; }
    public Guid AgentId { get; set; }
    public AgentEntity? Agent { get; set; }
    /// <summary>Konto in Kleinbuchstaben. Leer = das Gerät als Ganzes: noch keine Antwort, nicht erreicht oder ein Agent ohne Rückmeldung.</summary>
    public string AccountKey { get; set; } = "";
    public string Account { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Siehe <see cref="Shared.Contracts.NoticeStates"/>.</summary>
    public string State { get; set; } = "";
    public DateTimeOffset AtUtc { get; set; }
    public DateTimeOffset? ShownUtc { get; set; }
    /// <summary>Die Unterhaltung, in der dieser Benutzer geantwortet hat.</summary>
    public Guid? ChatId { get; set; }
    /// <summary>Warum es nicht ging, oder was ein Agent ohne Rückmeldung geantwortet hat.</summary>
    public string Info { get; set; } = "";
}
