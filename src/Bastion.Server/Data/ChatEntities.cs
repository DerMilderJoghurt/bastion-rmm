namespace Bastion.Server.Data;

/// <summary>Unterhaltung mit einem Benutzer an einem Gerät (ab 0.70.0). Sie gehört zu beidem: Wer sich einen PC teilt, sieht nur seine eigene.</summary>
public sealed class ChatEntity
{
    public Guid Id { get; set; }
    public Guid AgentId { get; set; }
    public AgentEntity? Agent { get; set; }
    /// <summary>Konto am Gerät in Kleinbuchstaben, zum Vergleichen.</summary>
    public string AccountKey { get; set; } = "";
    public string Account { get; set; } = "";
    /// <summary>Voller Name, falls das Gerät ihn kennt.</summary>
    public string Name { get; set; } = "";
    public bool Done { get; set; }
    public Guid? OwnerId { get; set; }
    public string? OwnerName { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset LastUtc { get; set; }
    /// <summary>Ein Techniker hat geschrieben, seit die Unterhaltung offen ist. Der Benutzer darf dann antworten.</summary>
    public bool CanAnswer { get; set; }
    public long LastId { get; set; }
    public long LastStaffId { get; set; }
    public long LastUserId { get; set; }
    /// <summary>Bis hier hat der Benutzer die Nachrichten bekommen.</summary>
    public long DeliveredId { get; set; }
    public long ReadId { get; set; }
    /// <summary>Bis hier hat ein Techniker gelesen.</summary>
    public long StaffReadId { get; set; }
}

public sealed class ChatMessageEntity
{
    public long Id { get; set; }
    public Guid ChatId { get; set; }
    public ChatEntity? Chat { get; set; }
    /// <summary>Siehe <see cref="Shared.Contracts.ChatKinds"/>.</summary>
    public string Kind { get; set; } = "";
    public Guid? UserId { get; set; }
    public string Author { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTimeOffset AtUtc { get; set; }
    /// <summary>Kennung vom Absender. Kommt dieselbe Nachricht zweimal an, zählt sie nur einmal.</summary>
    public Guid ClientId { get; set; }
    /// <summary>Datei zu dieser Nachricht (ab 0.70.1), der Name steht in <see cref="Text"/>. Der Inhalt liegt im Datenordner, siehe <see cref="Server.Chat.ChatStore"/>.</summary>
    public Guid? FileId { get; set; }
    public long FileSize { get; set; }
    /// <summary>Bildformat nach dem Inhalt der Datei (image/png …), leer = kein Bild.</summary>
    public string FileImage { get; set; } = "";
}
