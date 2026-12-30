namespace Bastion.Server.Data;

/// <summary>Kategorie in der Bibliothek, nur zum Ordnen.</summary>
public sealed class ScriptCategoryEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
}

/// <summary>
/// Skript in der Bibliothek. Was es tut, steht in seinen Fassungen (<see cref="ScriptVersionEntity"/>). Auf Geräten läuft nur die freigegebene,
/// auch wenn es schon eine neuere gibt.
/// </summary>
public sealed class ScriptEntity
{
    /// <summary>„Ungeprüft“, „Neue Fassung“ oder „Freigegeben“.</summary>
    public const string Unchecked = "unchecked", Newer = "newer", Released = "released";

    public Guid Id { get; set; }
    /// <summary>„Kennung für den Austausch“: Daran erkennt Bastion dasselbe Skript beim Import wieder.</summary>
    public Guid Key { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public Guid? CategoryId { get; set; }
    public ScriptCategoryEntity? Category { get; set; }
    /// <summary>Einsatz „Monitoring“ und „Job“.</summary>
    public bool ForChecks { get; set; }
    public bool ForJobs { get; set; }
    /// <summary>Einsatz „Workflow“ (ab 0.113.0), vorher zählte dort „Job“.</summary>
    public bool ForWorkflows { get; set; }

    /// <summary>Woher es stammt, null = selbst geschrieben oder die Quelle gibt es nicht mehr.</summary>
    public Guid? SourceId { get; set; }
    public ScriptSourceEntity? Source { get; set; }
    /// <summary>own, community, repo oder file. Bleibt stehen, auch wenn die Quelle entfernt ist.</summary>
    public string Origin { get; set; } = "own";
    /// <summary>Name der Quelle, zum Beispiel „beispiel-it/skripte“.</summary>
    public string OriginName { get; set; } = "";
    /// <summary>Datei in der Quelle.</summary>
    public string Path { get; set; } = "";
    public string License { get; set; } = "";
    public string Author { get; set; } = "";

    /// <summary>Neueste Fassung.</summary>
    public Guid? CurrentId { get; set; }
    public ScriptVersionEntity? Current { get; set; }
    /// <summary>Freigegebene Fassung, null = noch keine, dann ist das Skript gesperrt.</summary>
    public Guid? ReleasedId { get; set; }
    public ScriptVersionEntity? Release { get; set; }

    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; }
    public string UpdatedBy { get; set; } = "";

    public string State => ReleasedId is null ? Unchecked : ReleasedId == CurrentId ? Released : Newer;
}

/// <summary>Eine Fassung eines Skripts. Sie ändert sich nie, jedes Speichern legt eine neue an.</summary>
public sealed class ScriptVersionEntity
{
    public Guid Id { get; set; }
    public Guid ScriptId { get; set; }
    public ScriptEntity? Script { get; set; }
    /// <summary>1 = die erste.</summary>
    public int Number { get; set; }
    /// <summary>Skript, Eingaben, Rückgaben, Anzeige: <see cref="Library.ScriptDefinition"/> als JSON. Kennwörter stehen darin nur verschlüsselt.</summary>
    public string DefinitionJson { get; set; } = "{}";
    /// <summary>SHA-256 des Skripts, so wie es in der Quelle stand.</summary>
    public string Hash { get; set; } = "";
    /// <summary>Stand der Quelle auf GitHub.</summary>
    public string Commit { get; set; } = "";
    public DateTimeOffset? CommitUtc { get; set; }
    public string Note { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset? ReleasedUtc { get; set; }
    public string? ReleasedBy { get; set; }
}

/// <summary>Quelle für Skripte: ein Repository, ein Ordner darin, eine einzelne Datei oder ein Gist.</summary>
public sealed class ScriptSourceEntity
{
    public const string Repo = "repo", File = "file", Gist = "gist";

    public Guid Id { get; set; }
    public string Kind { get; set; } = Repo;
    public string Name { get; set; } = "";
    /// <summary>„besitzer/repo“, bei einem Gist seine Nummer.</summary>
    public string Repository { get; set; } = "";
    public string Branch { get; set; } = "";
    /// <summary>Ordner oder, bei einer einzelnen Datei, ihr Pfad.</summary>
    public string Path { get; set; } = "";
    /// <summary>Verschlüsselter Lese-Token.</summary>
    public string? Token { get; set; }
    /// <summary>Einmal am Tag nachsehen.</summary>
    public bool Daily { get; set; } = true;
    public string License { get; set; } = "";
    /// <summary>Stand, aus dem <see cref="FilesJson"/> stammt.</summary>
    public string Commit { get; set; } = "";
    public DateTimeOffset? CommitUtc { get; set; }
    /// <summary>Skripte in der Quelle: Liste aus <see cref="Library.SourceFile"/>.</summary>
    public string FilesJson { get; set; } = "[]";
    public DateTimeOffset? CheckedUtc { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
}

/// <summary>Ein Lauf eines Skripts auf einem Gerät: von Hand, als Test, als Check oder zur Selbstheilung. Läufe eines Jobs stehen bei <see cref="JobRunEntity"/>.</summary>
public sealed class ScriptRunEntity
{
    public const string ByHand = "manual", ByTest = "test", ByCheck = "check", ByHeal = "heal", ByCondition = "condition", ByBaseline = "baseline";

    /// <summary>Zugleich die Auftragsnummer am Gerät.</summary>
    public Guid Id { get; set; }
    /// <summary>null = das Skript gibt es nicht mehr, oder es war eigenes zur Selbstheilung.</summary>
    public Guid? ScriptId { get; set; }
    /// <summary>Welche Fassung lief, bleibt auch ohne das Skript stehen.</summary>
    public int Number { get; set; }
    public Guid AgentId { get; set; }
    /// <summary>Baustein von Bastion statt eines Skripts aus der Bibliothek (ab 0.113.0).</summary>
    public string? Block { get; set; }
    /// <summary>Selbst eingegebenes Skript oder Lauf auf mehreren Geräten (ab 0.117.0).</summary>
    public Guid? BatchId { get; set; }
    public string Name { get; set; } = "";
    public string Occasion { get; set; } = ByHand;
    public string Actor { get; set; } = "";
    /// <summary>Check, zu dem der Lauf gehört, wie in <see cref="CheckResultEntity"/>.</summary>
    public Guid? CheckId { get; set; }
    /// <summary>Zeitpunkt des Ergebnisses im Verlauf des Checks.</summary>
    public DateTimeOffset? ResultUtc { get; set; }
    /// <summary>Übergebene Werte je Eingabe, Kennwörter als ***.</summary>
    public string ValuesJson { get; set; } = "{}";
    public int Seconds { get; set; }
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset? FinishedUtc { get; set; }
    /// <summary>running, ok, warn oder bad.</summary>
    public string State { get; set; } = "running";
    public string Message { get; set; } = "";
    public int? ExitCode { get; set; }
    public string Output { get; set; } = "";
    public string Errors { get; set; } = "";
    /// <summary>Warum es nicht oder nicht zu Ende lief.</summary>
    public string? Problem { get; set; }
    /// <summary>Was mit den Rückgaben nicht ging, zum Beispiel ein falscher Typ.</summary>
    public string? Trouble { get; set; }
    /// <summary>Pfad der PowerShell oder Shell, die lief.</summary>
    public string Program { get; set; } = "";
    public long Milliseconds { get; set; }
    public bool TimedOut { get; set; }
    public bool Truncated { get; set; }
}

/// <summary>SNMP-Vorlage: welche Werte eine Geräteart nennt und was sie bedeuten. Ein Check „SNMP“ wertet sie aus.</summary>
public sealed class SnmpTemplateEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Maker { get; set; } = "";
    /// <summary>Geräteklasse, zum Beispiel USV.</summary>
    public string DeviceClass { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Zugang für Geräte, die keinen eigenen haben, siehe <see cref="Bastion.Shared.Contracts.SnmpOptions"/>.</summary>
    public string Version { get; set; } = "2c";
    public int Port { get; set; } = 161;
    public int TimeoutMs { get; set; } = 5000;
    public int Retries { get; set; } = 2;
    public string User { get; set; } = "";
    public string Level { get; set; } = "authPriv";
    public string Auth { get; set; } = "SHA-256";
    public string Privacy { get; set; } = "AES-128";
    /// <summary>Community und Kennwörter, verschlüsselt.</summary>
    public string? Secrets { get; set; }
    /// <summary>Liste aus <see cref="Library.SnmpTemplateItem"/>.</summary>
    public string ItemsJson { get; set; } = "[]";
    public DateTimeOffset UpdatedUtc { get; set; }
    public string UpdatedBy { get; set; } = "";
}

/// <summary>Ein Start auf mehreren Geräten oder ein selbst eingegebenes Skript (ab 0.117.0). Was herauskam, steht je Gerät in <see cref="ScriptRunEntity"/>.</summary>
public sealed class ScriptBatchEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>null = selbst eingegeben, oder das Skript gibt es nicht mehr.</summary>
    public Guid? ScriptId { get; set; }
    public int Number { get; set; }
    /// <summary>Selbst eingegebenes Skript samt Sprache als <see cref="Library.ScriptDefinition"/>, null = aus der Bibliothek. Zu sehen bekommt es nur, wer am Gerät die Shell benutzen darf.</summary>
    public string? DefinitionJson { get; set; }
    public string Actor { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public List<ScriptBatchDeviceEntity> Devices { get; set; } = [];
}

public sealed class ScriptBatchDeviceEntity
{
    public Guid BatchId { get; set; }
    public Guid AgentId { get; set; }
    /// <summary>null = noch nicht gestartet oder übersprungen.</summary>
    public Guid? RunId { get; set; }
    /// <summary>Warum es hier nicht lief.</summary>
    public string? Problem { get; set; }
}
