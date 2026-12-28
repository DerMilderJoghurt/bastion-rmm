namespace Bastion.Server.Data;

/// <summary>Kategorie, zu der Windows Update ein Update zählt (ab 0.98.0). Sie entstehen von selbst, sobald ein Gerät ein Update daraus meldet.</summary>
public sealed class PatchCategoryEntity
{
    public Guid Id { get; set; }
    /// <summary>Kennung laut Windows Update, auf allen Geräten gleich. null = nur der Name ist bekannt (Agents vor 0.94.0).</summary>
    public string? CategoryId { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>UpdateClassification, Product, ProductFamily oder Company.</summary>
    public string Type { get; set; } = "";
    /// <summary>auto = so wie Microsoft das einzelne Update bewertet, sonst eine eigene Bewertung, siehe <see cref="Patching.PatchRules.Severities"/>.</summary>
    public string Severity { get; set; } = "auto";
    /// <summary>So viele Tage nach dem Erscheinen installiert Bastion Updates daraus frühestens.</summary>
    public int DelayDays { get; set; }
    public DateTimeOffset SeenUtc { get; set; }
}

/// <summary>Richtlinie für Windows-Updates (ab 0.98.0). Für welche Geräte sie gilt, sagen Zuweisungen.</summary>
public sealed class PatchPolicyEntity : Patching.ITimetable
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; }
    /// <summary>Regeln aus Zuweisungen. Jede Regel verwendet höchstens eine Richtlinie.</summary>
    public List<Guid> Rules { get; set; } = [];
    /// <summary>Gelten mehrere Richtlinien für ein Gerät, gewinnt die höhere Zahl.</summary>
    public int Priority { get; set; }
    /// <summary>patch, pause oder windows, siehe <see cref="Patching.PatchRules.Modes"/>.</summary>
    public string Mode { get; set; } = "patch";
    /// <summary>Nur mit pause: Danach installiert die Richtlinie von selbst wieder. null = bis jemand sie umstellt.</summary>
    public DateTimeOffset? PausedUntilUtc { get; set; }
    /// <summary>Je Schweregrad, was mit einem Update passiert, als JSON (<see cref="Patching.PatchApproval"/>).</summary>
    public string ApprovalsJson { get; set; } = "{}";
    public bool Office { get; set; }
    /// <summary>now, timed oder every (ab 0.99.0).</summary>
    public string Schedule { get; set; } = "timed";
    /// <summary>Minuten seit Mitternacht in der Ortszeit des Geräts.</summary>
    public List<int> Times { get; set; } = [];
    /// <summary>War das Gerät zur Uhrzeit aus: skip, day oder next, siehe <see cref="Patching.Timetable.MissedChoices"/>.</summary>
    public string Missed { get; set; } = "skip";
    /// <summary>Installiert zusätzlich nach jedem Neustart des Geräts.</summary>
    public bool AtBoot { get; set; }
    /// <summary>Nur mit every: Abstand in Minuten, ab 0.99.0.</summary>
    public int Every { get; set; } = 240;
    /// <summary>Nur mit every: Der Abstand zählt ab dem Start des Geräts.</summary>
    public bool FromBoot { get; set; }
    DateTime? Patching.ITimetable.OnceAt => null;
    /// <summary>daily, weekly oder monthly.</summary>
    public string Repeat { get; set; } = "weekly";
    /// <summary>Bit 0 = Montag.</summary>
    public int Days { get; set; }
    public int MonthDay { get; set; }
    /// <summary>Monatlich an einem Wochentag aus <see cref="Days"/>: 1 bis 4 = der wievielte, 5 = der letzte. 0 = am <see cref="MonthDay"/>.</summary>
    public int MonthWeek { get; set; }
    /// <summary>Siehe <see cref="Patching.PatchRules.Restarts"/>.</summary>
    public string Restart { get; set; } = "never";
    /// <summary>Nur mit Rückfrage: Der Benutzer darf verschieben.</summary>
    public bool Postpone { get; set; }
    public int Asks { get; set; }
    /// <summary>Minuten bis zur nächsten Rückfrage.</summary>
    public int AskEvery { get; set; }
    /// <summary>Nur mit Rückfrage: So viele Minuten vor dem erzwungenen Neustart kommt je eine Vorwarnung.</summary>
    public List<int> Warnings { get; set; } = [30, 15, 5, 1];
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; }
    public string UpdatedBy { get; set; } = "";
}

/// <summary>Sperr-Regel (ab 0.98.0): behandelt einzelne Windows-Updates anders als die Richtlinie.</summary>
public sealed class PatchBlockEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>kb, id, title oder category.</summary>
    public string Criterion { get; set; } = "kb";
    public string Value { get; set; } = "";
    /// <summary>block, manual oder allow. Treffen mehrere zu, gewinnt die strengste.</summary>
    public string Effect { get; set; } = "block";
    /// <summary>Nur für diesen Kunden. Ohne Kunde und Regel gilt sie überall.</summary>
    public Guid? CustomerId { get; set; }
    /// <summary>Nur für die Geräte dieser Regel aus einer Zuweisung.</summary>
    public Guid? RuleId { get; set; }
    public bool Active { get; set; } = true;
    public string Comment { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
}

/// <summary>Von Hand eingeplantes Update auf einem Gerät (ab 0.98.0).</summary>
public sealed class PatchPlanEntity
{
    public const string Planned = "planned", Sent = "sent", Ended = "ended", Failed = "failed", Expired = "expired";
    public Guid Id { get; set; }
    public Guid AgentId { get; set; }
    public string UpdateId { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Kb { get; set; }
    /// <summary>now, policy oder time.</summary>
    public string Mode { get; set; } = "now";
    /// <summary>null = mit dem nächsten Termin der Richtlinie.</summary>
    public DateTimeOffset? DueUtc { get; set; }
    /// <summary>needed, always oder wie in der gewählten Richtlinie, null = nie.</summary>
    public string? Restart { get; set; }
    public string State { get; set; } = Planned;
    public Guid? RunId { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
}

/// <summary>Ein Durchgang mit Windows-Updates auf einem Gerät, nach Richtlinie oder von Hand (ab 0.98.0).</summary>
public sealed class PatchRunEntity
{
    public const string Sending = "sending", Running = "running", Ok = "ok", Failed = "failed", Undelivered = "undelivered";
    /// <summary>Im Durchgang: ein Teil der Updates ist fehlgeschlagen. Beim einzelnen Update: Windows hat es installiert, dabei aber Fehler gemeldet.</summary>
    public const string Partial = "partial";
    public const string RestartDue = "due", RestartAsked = "asked", RestartDone = "done", RestartFailed = "failed", RestartLate = "late";
    public Guid Id { get; set; }
    public Guid AgentId { get; set; }
    /// <summary>null = von Hand eingeplant.</summary>
    public Guid? PolicyId { get; set; }
    /// <summary>Name der Richtlinie zu diesem Zeitpunkt oder wer es eingeplant hat.</summary>
    public string By { get; set; } = "";
    /// <summary>slot, late oder boot, siehe <see cref="Patching.PatchRules.Occasions"/>.</summary>
    public string Occasion { get; set; } = "slot";
    /// <summary>Termin, zu dem der Durchgang gehört, oder der Neustart des Geräts.</summary>
    public DateTimeOffset SlotUtc { get; set; }
    /// <summary>Bis dahin versucht Bastion, das Gerät zu erreichen.</summary>
    public DateTimeOffset UntilUtc { get; set; }
    public string State { get; set; } = Sending;
    public string? JobId { get; set; }
    public string? Message { get; set; }
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset? FinishedUtc { get; set; }
    /// <summary>Wie <see cref="PatchPolicyEntity.Restart"/>.</summary>
    public string Restart { get; set; } = "never";
    public string? RestartState { get; set; }
    public string? RestartJobId { get; set; }
    public string? RestartMessage { get; set; }
    public List<PatchItemEntity> Items { get; set; } = [];
}

/// <summary>Ein Update in einem Durchgang.</summary>
public sealed class PatchItemEntity
{
    /// <summary>Bastion hatte nichts mehr zu tun: Das Update war schon installiert, oder Windows bot es nicht mehr an.</summary>
    public const string Gone = "gone";
    /// <summary>Windows meldete Erfolg, bietet das Update nach dem Neustart aber wieder an.</summary>
    public const string Again = "again";
    public Guid RunId { get; set; }
    public string UpdateId { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Kb { get; set; }
    /// <summary>running, ok, partial, failed, undelivered, gone oder again.</summary>
    public string State { get; set; } = PatchRunEntity.Running;
    public int? Code { get; set; }
    public string? Message { get; set; }
    public DateTimeOffset AtUtc { get; set; }
}
