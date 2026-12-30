using System.ComponentModel.DataAnnotations;

namespace Bastion.Server.Data;

/// <summary>Woher geteilte Einträge kommen: die Community und eigene Sammlungen auf GitHub (ab 0.111.0).</summary>
public sealed class CommunitySourceEntity
{
    public Guid Id { get; set; }
    /// <summary>Die öffentliche Community. Alles andere ist eine private Sammlung.</summary>
    public bool Main { get; set; }
    [MaxLength(100)] public string Name { get; set; } = "";
    [MaxLength(200)] public string Repository { get; set; } = "";
    [MaxLength(200)] public string Branch { get; set; } = "";
    [MaxLength(300)] public string Path { get; set; } = "";
    /// <summary>Lese-Token, mit den Schlüsseln des Servers verschlüsselt.</summary>
    public string? Token { get; set; }
    [MaxLength(64)] public string Commit { get; set; } = "";
    public DateTimeOffset? CheckedUtc { get; set; }
    public string? Error { get; set; }
    /// <summary>Verzeichnis der Einträge.</summary>
    public string EntriesJson { get; set; } = "[]";
    public string WishesJson { get; set; } = "[]";
    public DateTimeOffset CreatedUtc { get; set; }
    [MaxLength(64)] public string CreatedBy { get; set; } = "";
}

/// <summary>Was aus der Community, einer Sammlung oder einer Datei stammt, mit der Fassung, die hier gilt.</summary>
public sealed class CommunityImportEntity
{
    public Guid Id { get; set; }
    /// <summary>Kam als Teil dieses Eintrags mit, zum Beispiel das Skript eines Jobs.</summary>
    public Guid? ParentId { get; set; }
    [MaxLength(20)] public string Kind { get; set; } = "";
    /// <summary>Kennung des Eintrags hier, je nach Art eine Id oder ein Name.</summary>
    [MaxLength(400)] public string Local { get; set; } = "";
    /// <summary>null = aus einer Datei.</summary>
    public Guid? SourceId { get; set; }
    /// <summary>Kennung des Eintrags in der Quelle: Konto und Id.</summary>
    [MaxLength(500)] public string Entry { get; set; } = "";
    [MaxLength(200)] public string Name { get; set; } = "";
    public int Version { get; set; }
    [MaxLength(64)] public string Hash { get; set; } = "";
    /// <summary>Der Eintrag, so wie er übernommen wurde.</summary>
    public string EntryJson { get; set; } = "{}";
    /// <summary>Stand hier gleich nach dem Übernehmen. Weicht er ab, hat jemand etwas angepasst.</summary>
    [MaxLength(64)] public string Mark { get; set; } = "";
    /// <summary>Der Stand hier vor der letzten neuen Fassung, für „Zurück zur vorigen Fassung“.</summary>
    public string? BeforeJson { get; set; }
    public string? BeforeEntryJson { get; set; }
    public int BeforeVersion { get; set; }
    public DateTimeOffset ImportedUtc { get; set; }
    [MaxLength(64)] public string ImportedBy { get; set; } = "";
}

/// <summary>Was von hier in der Community steht.</summary>
public sealed class CommunityShareEntity
{
    public const string Sent = "sent", Published = "published", Refused = "refused", Withdrawn = "withdrawn";
    public Guid Id { get; set; }
    [MaxLength(20)] public string Kind { get; set; } = "";
    [MaxLength(400)] public string Local { get; set; } = "";
    /// <summary>Kennung des Eintrags, bleibt über alle Fassungen gleich.</summary>
    public Guid Entry { get; set; }
    /// <summary>Nummer auf GitHub. 0 = dort gelöscht.</summary>
    public int Issue { get; set; }
    /// <summary>Benutzer, über dessen eigenes Konto geteilt wurde. null = das Konto dieses Bastion.</summary>
    public Guid? UserId { get; set; }
    public long GitHubId { get; set; }
    [MaxLength(100)] public string Login { get; set; } = "";
    [MaxLength(200)] public string Name { get; set; } = "";
    /// <summary>Prüfsumme dessen, was zuletzt hinausging.</summary>
    [MaxLength(64)] public string Hash { get; set; } = "";
    public int Version { get; set; }
    [MaxLength(20)] public string State { get; set; } = Sent;
    public string? Note { get; set; }
    /// <summary>Was im Fenster „Teilen“ stand, für die nächste Fassung.</summary>
    public string FormJson { get; set; } = "{}";
    public DateTimeOffset SharedUtc { get; set; }
    [MaxLength(64)] public string SharedBy { get; set; } = "";
}

/// <summary>Verbundenes GitHub-Konto. Die Token stehen nur verschlüsselt hier und nirgends sonst.</summary>
public sealed class GitHubAccountEntity
{
    public Guid Id { get; set; }
    /// <summary>null = das Konto dieses Bastion.</summary>
    public Guid? UserId { get; set; }
    public UserEntity? User { get; set; }
    public long GitHubId { get; set; }
    [MaxLength(100)] public string Login { get; set; } = "";
    public string AccessToken { get; set; } = "";
    public DateTimeOffset? ExpiresUtc { get; set; }
    public string? RefreshToken { get; set; }
    public DateTimeOffset? RefreshExpiresUtc { get; set; }
    public DateTimeOffset ConnectedUtc { get; set; }
    [MaxLength(64)] public string ConnectedBy { get; set; } = "";
    /// <summary>Warum es neu verbunden werden muss.</summary>
    public string? Problem { get; set; }
}

/// <summary>Bewertung, die von hier kam. Je Konto und Eintrag höchstens eine je Art.</summary>
public sealed class CommunityVoteEntity
{
    public const string Up = "up", Works = "works", Report = "report", Wish = "wish";
    public Guid Id { get; set; }
    public int Issue { get; set; }
    public long GitHubId { get; set; }
    [MaxLength(10)] public string Kind { get; set; } = "";
    /// <summary>Kennung der Reaktion oder des Kommentars auf GitHub.</summary>
    public long Remote { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    [MaxLength(64)] public string By { get; set; } = "";
}

/// <summary>Verlauf eines Wunsches oder Fehlers auf GitHub, wie er zuletzt war.</summary>
public sealed class CommunityTalkEntity
{
    public int Issue { get; set; }
    public string Json { get; set; } = "";
    /// <summary>Letzte Antwort oder Änderung des Stands.</summary>
    public DateTimeOffset? LastUtc { get; set; }
    public DateTimeOffset CheckedUtc { get; set; }
}

/// <summary>Bis wohin ein Benutzer den Verlauf gelesen hat.</summary>
public sealed class CommunityReadEntity
{
    public Guid UserId { get; set; }
    public UserEntity? User { get; set; }
    public int Issue { get; set; }
    public DateTimeOffset AtUtc { get; set; }
}
