namespace Bastion.Server.Data;

/// <summary>Aufgabe, die von selbst auf Geräten läuft (ab 0.100.0). Auf einem Gerät gelten alle zutreffenden Jobs, keiner verdrängt einen anderen.</summary>
public sealed class JobEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Ausgeschaltet läuft er nicht nach Plan, von Hand geht es weiter.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Siehe <see cref="Jobs.JobKinds"/>.</summary>
    public string Kind { get; set; } = "";
    /// <summary>Was er tut: <see cref="Jobs.JobOptions"/> als JSON.</summary>
    public string OptionsJson { get; set; } = "{}";
    /// <summary>Regeln aus Zuweisungen. Eine Regel darf zu mehreren Jobs gehören.</summary>
    public List<Guid> Rules { get; set; } = [];
    /// <summary>Geräte, die zusätzlich dabei sind. Ohne Regeln und mit genau einem Gerät ist es ein Job nur für dieses Gerät.</summary>
    public List<Guid> Devices { get; set; } = [];

    /// <summary>timed, every, once, device (einmal je Gerät) oder none, siehe <see cref="Jobs.JobPlan"/>.</summary>
    public string Schedule { get; set; } = Jobs.JobPlan.Timed;
    /// <summary>Minuten seit Mitternacht, Ortszeit des Geräts.</summary>
    public List<int> Times { get; set; } = [];
    /// <summary>daily, weekly, monthly, quarterly oder yearly.</summary>
    public string Repeat { get; set; } = "weekly";
    /// <summary>Bit 0 = Montag.</summary>
    public int Days { get; set; }
    /// <summary>1 bis 31. Gibt es den Tag in einem Monat nicht, zählt der letzte.</summary>
    public int MonthDay { get; set; } = 1;
    /// <summary>1 bis 4 = der wievielte Wochentag aus <see cref="Days"/>, 5 = der letzte, 0 = am <see cref="MonthDay"/>.</summary>
    public int MonthWeek { get; set; }
    /// <summary>Vierteljährlich 1 bis 3 (Monat im Quartal), jährlich 1 bis 12.</summary>
    public int Month { get; set; } = 1;
    /// <summary>Nur mit every: Abstand in Minuten.</summary>
    public int Every { get; set; } = 240;
    public bool FromBoot { get; set; }
    /// <summary>Nur mit once, Ortszeit des Geräts.</summary>
    public DateTime? OnceAt { get; set; }
    /// <summary>Nur mit device: frühestens an diesem Tag und nur in dieser Zeit (Minuten seit Mitternacht), alles in der Ortszeit des Geräts.</summary>
    public DateTime? FirstAt { get; set; }
    public int? WindowFrom { get; set; }
    public int? WindowTo { get; set; }
    /// <summary>Zusätzlich nach jedem Start des Geräts, <see cref="BootDelay"/> Sekunden danach. null = wie in den Einstellungen.</summary>
    public bool AtBoot { get; set; }
    public int? BootDelay { get; set; }
    /// <summary>So viele Minuten lässt sich ein verpasster Lauf nachholen, 0 = gar nicht.</summary>
    public int CatchUp { get; set; }

    /// <summary>Feiertage: leer = egal, skip = auslassen, only = nur dann (ab 0.113.0).</summary>
    public string Holidays { get; set; } = "";
    /// <summary>Vorher absichern: leer, point (Wiederherstellungspunkt) oder snapshot (VM).</summary>
    public string Secure { get; set; } = "";
    /// <summary>In Wellen: <see cref="Jobs.JobWaves"/> als JSON, null = alle auf einmal.</summary>
    public string? WavesJson { get; set; }

    /// <summary>none, warn oder bad.</summary>
    public string Alarm { get; set; } = "warn";
    /// <summary>Alarm, wenn der Lauf mit einer Warnung endet (ab 0.113.0), Werte wie bei <see cref="Alarm"/>.</summary>
    public string WarnAlarm { get; set; } = "warn";
    /// <summary>Nach einem Fehler einmal erneut versuchen, 0 = nein.</summary>
    public int RetryMinutes { get; set; }

    /// <summary>Seit wann dieser Zeitplan gilt. Termine davor zählen nicht.</summary>
    public DateTimeOffset PlanUtc { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; }
    public string UpdatedBy { get; set; } = "";
    /// <summary>„Abgebrochen“: Ein Job nur für ein Gerät bleibt danach ausgeschaltet stehen. Wer ihn wieder einschaltet, hebt es auf.</summary>
    public DateTimeOffset? CancelledUtc { get; set; }
    public string? CancelledBy { get; set; }
    /// <summary>In dessen Namen Nachrichten an Benutzer hinausgehen.</summary>
    public Guid? UserId { get; set; }
}

/// <summary>Ein Lauf eines Jobs auf einem Gerät (ab 0.100.0). Je Job und Gerät ist höchstens einer offen.</summary>
public sealed class JobRunEntity
{
    public const string Waiting = "waiting", Running = "running", Ok = "ok", Warning = "warn", Failed = "bad", Expired = "expired", Cancelled = "cancelled", Skipped = "skipped";
    /// <summary>Auslöser: Zeitplan, Systemstart, von Hand, einmal je Gerät oder ein neuer Versuch.</summary>
    public const string BySlot = "slot", ByBoot = "boot", ByHand = "manual", ByDevice = "device", ByRetry = "retry";

    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public JobEntity? Job { get; set; }
    public Guid AgentId { get; set; }
    public string State { get; set; } = Waiting;
    public string Occasion { get; set; } = BySlot;
    /// <summary>Wer ihn von Hand gestartet hat.</summary>
    public string By { get; set; } = "";
    /// <summary>Geplanter Zeitpunkt.</summary>
    public DateTimeOffset SlotUtc { get; set; }
    /// <summary>Vorher beginnt er nicht, danach verfällt er.</summary>
    public DateTimeOffset DueUtc { get; set; }
    public DateTimeOffset UntilUtc { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset? StartedUtc { get; set; }
    public DateTimeOffset? FinishedUtc { get; set; }
    /// <summary>Er begann, lange nachdem er dran war.</summary>
    public bool Late { get; set; }
    /// <summary>Welle, zu der er gehört, 0 = keine. Spätere Wellen warten, bis die davor gut ausgegangen sind.</summary>
    public int Wave { get; set; }
    /// <summary>1 = erster Versuch.</summary>
    public int Attempt { get; set; } = 1;
    public string Message { get; set; } = "";
    /// <summary>Was Bastion Schritt für Schritt getan hat, je Zeile mit Uhrzeit. Kennwörter und Schlüssel stehen nie darin.</summary>
    public string Log { get; set; } = "";
    /// <summary>Ausgabe vom Gerät.</summary>
    public string Output { get; set; } = "";
    public int? Code { get; set; }
    /// <summary>Was das Gerät als Fehler ausgegeben hat.</summary>
    public string Errors { get; set; } = "";
    /// <summary>„Erledigt“: Jemand hat den Fehler gesehen. Der Lauf bleibt fehlgeschlagen.</summary>
    public DateTimeOffset? AckUtc { get; set; }
    public string? AckBy { get; set; }
    public string? AckNote { get; set; }
    /// <summary>Worauf er wartet, je nach Art, siehe <see cref="Jobs.JobStep"/>.</summary>
    public string? StepJson { get; set; }
    /// <summary>
    /// Aus dem Verlauf gelöscht (ab 0.113.0): Ergebnis und Ausgaben sind weg, es bleibt nur, dass es diesen Lauf gab. Sonst holte der Zeitplan ihn nach, und
    /// „einmal je Gerät“ liefe noch einmal. Abfragen sehen solche Läufe nicht, der Zeitplan nimmt <see cref="Jobs.JobService.Everything"/>.
    /// </summary>
    public bool Removed { get; set; }

    public bool Open => State is Waiting or Running;
}

/// <summary>Alarm zu einem Job auf einem Gerät (ab 0.100.0). Der nächste erfolgreiche Lauf schließt ihn. Steht unter „Alarme“ im Reiter „Jobs“.</summary>
public sealed class JobAlarmEntity
{
    public long Id { get; set; }
    public Guid JobId { get; set; }
    public Guid AgentId { get; set; }
    /// <summary>warn oder bad, so wie der Job es vorgibt.</summary>
    public string Level { get; set; } = "warn";
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset? EndedUtc { get; set; }
    public string? EndReason { get; set; }
    /// <summary>Bestätigt oder zurückgestellt, wie bei <see cref="CheckAlarmEntity"/>.</summary>
    public DateTimeOffset? HandledUtc { get; set; }
    public string? HandledBy { get; set; }
    public string? HandledNote { get; set; }
    public DateTimeOffset? SnoozeUntilUtc { get; set; }

    public bool Handled(DateTimeOffset now) => HandledUtc is not null && (SnoozeUntilUtc is null || SnoozeUntilUtc > now);
    public void Reopen() => (HandledUtc, HandledBy, HandledNote, SnoozeUntilUtc) = (null, null, null, null);
}
