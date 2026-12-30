namespace Bastion.Server.Data;

/// <summary>Workflow oder Baustein (ab 0.111.0). Auslöser, Bedingungen und Schritte stehen in <see cref="DefinitionJson"/>, siehe Workflows.WorkflowDefinition.</summary>
public sealed class WorkflowEntity
{
    /// <summary>Ein Baustein hat nur Schritte und läuft in anderen Workflows mit.</summary>
    public const string Whole = "workflow", Block = "block";

    public Guid Id { get; set; }
    /// <summary>Kennung für den Austausch: Daran erkennt Bastion denselben Workflow beim Import wieder.</summary>
    public Guid Key { get; set; }
    public string Kind { get; set; } = Whole;
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Enabled { get; set; }
    public List<string> Tags { get; set; } = [];
    public string DefinitionJson { get; set; } = "{}";
    /// <summary>Nummer der Fassung, steigt mit jedem Speichern.</summary>
    public int Number { get; set; } = 1;

    /// <summary>Wer zuletzt gespeichert oder eingeschaltet hat. Mit dessen Rechten laufen alle Schritte.</summary>
    public Guid? OwnerId { get; set; }
    /// <summary>Prüfsumme des Schlüssels der Webadresse. Den Schlüssel selbst zeigt Bastion nur einmal.</summary>
    public byte[]? HookHash { get; set; }
    public DateTimeOffset? HookUtc { get; set; }
    /// <summary>So viele Minuten spart ein erfolgreicher Lauf, vom Benutzer eingetragen. 0 = keine Angabe.</summary>
    public int Minutes { get; set; }
    /// <summary>Importiert oder von einer KI entworfen und noch von niemandem in der Oberfläche eingeschaltet.</summary>
    public bool Unchecked { get; set; }
    /// <summary>own, file, ai oder community.</summary>
    public string Origin { get; set; } = "own";
    /// <summary>Nächster Termin, nur mit Zeitplan.</summary>
    public DateTimeOffset? NextUtc { get; set; }
    /// <summary>Warum Bastion ihn angehalten hat, zum Beispiel ein fehlendes Recht.</summary>
    public string? Problem { get; set; }

    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; }
    public string UpdatedBy { get; set; } = "";
}

/// <summary>Frühere Fassung eines Workflows.</summary>
public sealed class WorkflowVersionEntity
{
    public Guid Id { get; set; }
    public Guid WorkflowId { get; set; }
    public int Number { get; set; }
    public string Name { get; set; } = "";
    public string DefinitionJson { get; set; } = "{}";
    public string Note { get; set; } = "";
    public DateTimeOffset SavedUtc { get; set; }
    public string SavedBy { get; set; } = "";
}

/// <summary>Ein Lauf für ein Gerät, oder ohne Gerät. Er behält seinen Plan, auch wenn der Workflow sich danach ändert.</summary>
public sealed class WorkflowRunEntity
{
    public const string Waiting = "waiting", Running = "running", Approval = "approval", Ok = "ok", Partly = "partly", Failed = "failed", Stopped = "stopped", Nothing = "nothing";
    public static readonly string[] Open = [Waiting, Running, Approval];

    public Guid Id { get; set; }
    public Guid? WorkflowId { get; set; }
    public string Name { get; set; } = "";
    public int Number { get; set; }
    /// <summary>Gerät mit Agent oder Netzwerkgerät, null = der Lauf gehört zu keinem Gerät.</summary>
    public Guid? DeviceId { get; set; }
    public bool Network { get; set; }
    /// <summary>Kein Gerät, sondern ein Microsoft 365 (ab 0.116.0).</summary>
    public bool Cloud { get; set; }
    /// <summary>Name und Ort beim Start, damit der Verlauf auch nach dem Entfernen lesbar bleibt.</summary>
    public string Device { get; set; } = "";
    public string Place { get; set; } = "";
    public Guid? CustomerId { get; set; }
    /// <summary>Art des Auslösers und was genau passiert ist.</summary>
    public string Trigger { get; set; } = "";
    public string Reason { get; set; } = "";
    /// <summary>Wer ihn gestartet hat, leer = Bastion selbst.</summary>
    public string By { get; set; } = "";
    public Guid? OwnerId { get; set; }
    public string State { get; set; } = Waiting;
    /// <summary>then, else oder leer.</summary>
    public string Branch { get; set; } = "";
    public int Position { get; set; }
    public string PlanJson { get; set; } = "[]";
    /// <summary>Angaben des Auslösers, Eingaben und Ergebnisse der Schritte. Kennwörter stehen verschlüsselt darin und verschwinden am Ende.</summary>
    public string DataJson { get; set; } = "{}";
    public string LogJson { get; set; } = "[]";
    public DateTimeOffset? WakeUtc { get; set; }
    public Guid? ParentId { get; set; }
    /// <summary>Alle Läufe desselben Auslösers.</summary>
    public Guid BatchId { get; set; }
    /// <summary>Workflows, die zu diesem Lauf geführt haben.</summary>
    public List<Guid> Chain { get; set; } = [];
    public string Message { get; set; } = "";
    public int Minutes { get; set; }
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset? FinishedUtc { get; set; }
}

/// <summary>Was die Auslöser zuletzt gesehen haben, je Quelle eine Zeile.</summary>
public sealed class WorkflowMarkEntity
{
    public string Key { get; set; } = "";
    public string Json { get; set; } = "";
}

/// <summary>Festgehaltener Stand eines Geräts, zum Beispiel vor dem Ausmustern.</summary>
public sealed class WorkflowRecordEntity
{
    public Guid Id { get; set; }
    public Guid? RunId { get; set; }
    public Guid? DeviceId { get; set; }
    public Guid? CustomerId { get; set; }
    public string Device { get; set; } = "";
    public string Place { get; set; } = "";
    public string By { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTimeOffset AtUtc { get; set; }
}

/// <summary>Meldung an einen Benutzer in Bastion, die Glocke oben zeigt sie.</summary>
public sealed class WorkflowNoticeEntity
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public string Link { get; set; } = "";
    public DateTimeOffset AtUtc { get; set; }
    public DateTimeOffset? ReadUtc { get; set; }
}

/// <summary>Zeile einer Sammelmeldung, die noch nicht verschickt ist.</summary>
public sealed class WorkflowDigestEntity
{
    public Guid Id { get; set; }
    public Guid? WorkflowId { get; set; }
    public string Name { get; set; } = "";
    public string To { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTimeOffset AtUtc { get; set; }
    public DateTimeOffset DueUtc { get; set; }
}
