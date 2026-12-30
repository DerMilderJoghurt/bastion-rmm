namespace Bastion.Server.Data;

/// <summary>Datei zum Verteilen (ab 0.113.0). Der Inhalt liegt im Paketspeicher, gelöscht wird sie, sobald kein Job, kein Workflow und keine Vorgabe sie mehr nennt.</summary>
public sealed class BlockFileEntity
{
    public string Sha256 { get; set; } = "";
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
}

/// <summary>Vorgabe für Geräte (ab 0.113.0): ein Baustein mit Werten, der über Zuweisungen gilt. Bastion sieht regelmäßig nach und stellt Abweichungen auf Wunsch zurück.</summary>
public sealed class BaselineEntity
{
    /// <summary>Aus, nur melden oder durchsetzen.</summary>
    public const string Off = "off", Report = "report", Enforce = "enforce";

    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Siehe <see cref="Blocks.BlockCatalog"/>. Lässt sich danach nicht mehr ändern.</summary>
    public string Block { get; set; } = "";
    public string Level { get; set; } = Report;
    /// <summary>Werte für den Baustein, Kennwörter verschlüsselt.</summary>
    public string ValuesJson { get; set; } = "{}";
    /// <summary>Regeln aus Zuweisungen.</summary>
    public List<Guid> Rules { get; set; } = [];
    /// <summary>Zählt mit jeder Änderung hoch, dann sehen alle Geräte neu nach.</summary>
    public int Revision { get; set; } = 1;
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; }
    public string UpdatedBy { get; set; } = "";
}

/// <summary>Stand einer Vorgabe auf einem Gerät. Bleibt stehen, bis alles zurückgestellt ist, auch wenn es die Vorgabe nicht mehr gibt.</summary>
public sealed class BaselineStateEntity
{
    public const string Waiting = "waiting", Ok = "ok", Differs = "diff", Failed = "failed";

    public Guid AgentId { get; set; }
    public Guid BaselineId { get; set; }
    public string Block { get; set; } = "";
    public string State { get; set; } = Waiting;
    public string Message { get; set; } = "";
    /// <summary>Was im Einzelnen stimmt, abweicht oder geändert wurde.</summary>
    public string? RowsJson { get; set; }
    /// <summary>Bastion hat hier schon etwas geändert, das sich zurückstellen lässt.</summary>
    public bool Applied { get; set; }
    /// <summary>Fassung und Stufe beim letzten Nachsehen.</summary>
    public int Revision { get; set; }
    public string Level { get; set; } = "";
    public DateTimeOffset? CheckedUtc { get; set; }
    /// <summary>Seit wann dieser Stand gilt.</summary>
    public DateTimeOffset? SinceUtc { get; set; }
    public DateTimeOffset? TriedUtc { get; set; }
}

/// <summary>Telegram-Konto eines Benutzers (ab 0.113.0). Nur darüber kann er einen Workflow freigeben.</summary>
public sealed class TelegramLinkEntity
{
    public Guid UserId { get; set; }
    public long ChatId { get; set; }
    /// <summary>So nennt Telegram das Konto, nur zum Anzeigen.</summary>
    public string Name { get; set; } = "";
    public DateTimeOffset LinkedUtc { get; set; }
}

/// <summary>Verschickte Frage nach einer Freigabe. Sie gilt einmal, nur für diese Person und nur bis zum Ablauf.</summary>
public sealed class TelegramAskEntity
{
    /// <summary>Prüfsumme des Zeichens hinter den Knöpfen, das Zeichen selbst steht nirgends.</summary>
    public string Hash { get; set; } = "";
    public Guid UserId { get; set; }
    public Guid RunId { get; set; }
    /// <summary>Schritt, nach dem gefragt wurde. Steht der Lauf schon woanders, zählt die Antwort nicht.</summary>
    public string Step { get; set; } = "";
    public long ChatId { get; set; }
    public long MessageId { get; set; }
    public DateTimeOffset ExpiresUtc { get; set; }
}
