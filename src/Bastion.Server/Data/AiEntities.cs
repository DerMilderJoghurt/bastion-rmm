namespace Bastion.Server.Data;

/// <summary>Ein KI-Anbieter für den KI-Chat (ab 0.113.0). Der Schlüssel steht verschlüsselt in <see cref="ConfigJson"/>.</summary>
public sealed class AiProviderEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Template { get; set; } = "";
    public bool Enabled { get; set; }
    public int Order { get; set; }
    public string ConfigJson { get; set; } = "{}";
    public DateTimeOffset CreatedUtc { get; set; }
}

/// <summary>Eine Unterhaltung mit der KI. Sie gehört einem Benutzer. Andere sehen sie nur, wenn er sie öffentlich macht, und schreiben kann darin immer nur er.</summary>
public sealed class AiChatEntity
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Title { get; set; } = "";
    public Guid? ProviderId { get; set; }
    public string Model { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset ActiveUtc { get; set; }
    public bool Public { get; set; }
    /// <summary>Steht in der Liste des Besitzers oben.</summary>
    public bool Pinned { get; set; }
    /// <summary>Seitdem im Papierkorb.</summary>
    public DateTimeOffset? DeletedUtc { get; set; }
    /// <summary>Antworten, die der Besitzer noch nicht gesehen hat.</summary>
    public int Unread { get; set; }
    /// <summary>Platzhalter und echte Werte, solange der Anbieter keine Kundendaten sehen soll (AiMask).</summary>
    public string? MaskJson { get; set; }
}

public sealed class AiMessageEntity
{
    public long Id { get; set; }
    public Guid ChatId { get; set; }
    /// <summary>user, assistant, tool oder note. Eine Notiz kommt von Bastion, etwa das Ergebnis eines freigegebenen Plans.</summary>
    public string Role { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>Aufrufe der KI, das Werkzeug zu einem Ergebnis oder der Plan, siehe AiChats.</summary>
    public string? DataJson { get; set; }
    /// <summary>Welches Modell geantwortet hat.</summary>
    public string? Model { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public DateTimeOffset TimeUtc { get; set; }
}

/// <summary>Ein Bild oder eine Datei zu einer Frage. Ohne Nachricht ist sie nur hochgeladen und verschwindet nach einem Tag.</summary>
public sealed class AiFileEntity
{
    public const string Image = "image", Pdf = "pdf", Plain = "text";
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid? ChatId { get; set; }
    public long? MessageId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Am Inhalt erkannt, nie vom Browser übernommen.</summary>
    public string Type { get; set; } = "";
    /// <summary>image, pdf oder text.</summary>
    public string Kind { get; set; } = "";
    public int Size { get; set; }
    public byte[] Data { get; set; } = [];
    public DateTimeOffset CreatedUtc { get; set; }
}

/// <summary>Vorlage für eine Frage oder feste Anweisung an die KI, für einen Benutzer oder für alle.</summary>
public sealed class AiPromptEntity
{
    public const string Prompt = "prompt", Rule = "rule";
    public Guid Id { get; set; }
    /// <summary>null = für alle.</summary>
    public Guid? UserId { get; set; }
    public string Kind { get; set; } = Prompt;
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
}

/// <summary>Was ein Benutzer an einem Tag mit einem Modell verbraucht hat. Bleibt stehen, auch wenn er seine Chats löscht.</summary>
public sealed class AiUsageEntity
{
    public Guid UserId { get; set; }
    public DateOnly Day { get; set; }
    /// <summary>Name des Anbieters zu diesem Zeitpunkt.</summary>
    public string Provider { get; set; } = "";
    public string Model { get; set; } = "";
    public int Questions { get; set; }
    public long Input { get; set; }
    /// <summary>So viele Tokens der Eingabe kamen aus dem Zwischenspeicher des Anbieters.</summary>
    public long Cached { get; set; }
    public long Output { get; set; }
    /// <summary>In Euro, nach den Preisen, die in den Einstellungen standen.</summary>
    public decimal Cost { get; set; }
    /// <summary>Tokens ohne eingetragenen Preis.</summary>
    public long Unpriced { get; set; }
}

/// <summary>Frage nach Zeitplan (ab 0.113.0). Sie läuft mit den Rechten des Benutzers und liest nur.</summary>
public sealed class AiScheduleEntity
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public Guid? ProviderId { get; set; }
    public string Model { get; set; } = "";
    public bool Enabled { get; set; }
    /// <summary>Bit 0 = Montag.</summary>
    public int Days { get; set; }
    /// <summary>Minuten seit Mitternacht in der Ortszeit des Servers.</summary>
    public int Minute { get; set; }
    /// <summary>An die Adresse im eigenen Konto.</summary>
    public bool Mail { get; set; }
    /// <summary>An das eigene, verknüpfte Telegram.</summary>
    public bool Telegram { get; set; }
    public DateTimeOffset? NextUtc { get; set; }
    public DateTimeOffset? LastUtc { get; set; }
    public string? LastProblem { get; set; }
    public Guid? LastChatId { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
}
