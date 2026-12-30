namespace Bastion.Server.Data;

/// <summary>Regel für Benachrichtigungen (ab 0.112.0). Was sie trifft und wohin sie sendet, steht in <see cref="SettingsJson"/>, siehe Notifications.NotifyRule.</summary>
public sealed class NotifyRuleEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Enabled { get; set; }
    /// <summary>Bastion geht die Regeln von oben nach unten durch.</summary>
    public int Order { get; set; }
    /// <summary>Was vorher begonnen hat, meldet die Regel nicht.</summary>
    public DateTimeOffset SinceUtc { get; set; }
    public string SettingsJson { get; set; } = "{}";
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; }
    public string UpdatedBy { get; set; } = "";
}

/// <summary>Eine Meldung an einen Empfänger: geplant, zurückgehalten, gesendet oder gescheitert.</summary>
public sealed class NotifyDeliveryEntity
{
    /// <summary>Beginn, schlimmer geworden, Erinnerung, Entwarnung, einmaliges Ereignis.</summary>
    public const string Open = "open", Worse = "worse", Remind = "remind", End = "end", Once = "once";
    /// <summary>Held = in der Ruhezeit zurückgehalten. Dropped = nicht mehr nötig oder verworfen.</summary>
    public const string Waiting = "waiting", Held = "held", Sent = "sent", Failed = "failed", Dropped = "dropped";

    public long Id { get; set; }
    /// <summary>null = die Regel gibt es nicht mehr.</summary>
    public Guid? RuleId { get; set; }
    public string Rule { get; set; } = "";
    /// <summary>Siehe Notifications.NotifyEvents.</summary>
    public string Event { get; set; } = "";
    public string Kind { get; set; } = Open;
    /// <summary>Dieser eine Vorfall, zum Beispiel ein Alarm.</summary>
    public string Incident { get; set; } = "";
    /// <summary>Dasselbe Problem am selben Gerät, auch wenn es wiederkommt.</summary>
    public string Source { get; set; } = "";
    /// <summary>0 = Hinweis, 1 = Warnung, 2 = kritisch.</summary>
    public short Level { get; set; }

    public string Channel { get; set; } = "";
    /// <summary>Leer = wie im Kanal eingetragen.</summary>
    public string Recipient { get; set; } = "";

    public Guid? DeviceId { get; set; }
    public bool Network { get; set; }
    /// <summary>Microsoft 365 eines Kunden, kein Gerät (ab 0.115.0).</summary>
    public bool Cloud { get; set; }
    public Guid? SiteId { get; set; }
    public Guid? CustomerId { get; set; }
    public string Device { get; set; } = "";
    public string Site { get; set; } = "";
    public string Customer { get; set; } = "";
    /// <summary>Name des Checks, leer bei anderen Meldungen.</summary>
    public string Check { get; set; } = "";
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    /// <summary>Seit wann es so ist.</summary>
    public DateTimeOffset AtUtc { get; set; }

    public string State { get; set; } = Waiting;
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset DueUtc { get; set; }
    public DateTimeOffset? SentUtc { get; set; }
    public int Attempts { get; set; }
    public string? Error { get; set; }
    /// <summary>Tatsächlicher Kanal, wenn der Ersatz einspringen musste.</summary>
    public string? Via { get; set; }
    /// <summary>Kennung der Nachricht beim Empfänger, damit die Entwarnung darauf antworten kann.</summary>
    public string? Reference { get; set; }
    /// <summary>Zusammen in einer Nachricht verschickt.</summary>
    public Guid? BatchId { get; set; }
    public string? Subject { get; set; }
    public string? Body { get; set; }
    /// <summary>Vorfall vorbei. null = läuft noch.</summary>
    public DateTimeOffset? ClosedUtc { get; set; }
}

/// <summary>Was sich Bastion zwischen zwei Durchgängen merkt.</summary>
public sealed class NotifyMarkEntity
{
    public string Key { get; set; } = "";
    public string Json { get; set; } = "{}";
}
