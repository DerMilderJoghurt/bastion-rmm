namespace Bastion.Server.Data;

/// <summary>Verwaltetes Admin-Konto eines Geräts (ab 0.70.0). Die Kennwörter stehen in <see cref="AdminPasswordEntity"/>.</summary>
public sealed class AdminAccountEntity
{
    public Guid AgentId { get; set; }
    public string Account { get; set; } = "";
    /// <summary>Siehe <see cref="AdminPasswords.AccountStates"/>.</summary>
    public string State { get; set; } = "";
    /// <summary>Warum es nicht weitergeht, in Worten für die Oberfläche.</summary>
    public string? Message { get; set; }
    /// <summary>Jemand hat „Jetzt wechseln“ gedrückt, solange das Gerät offline war.</summary>
    public string? RequestedBy { get; set; }
    public DateTimeOffset? ViewedUtc { get; set; }
    public string? ViewedBy { get; set; }
    /// <summary>Letzte Antwort des Geräts.</summary>
    public DateTimeOffset? CheckedUtc { get; set; }
    public DateTimeOffset? AttemptUtc { get; set; }
}

/// <summary>
/// Ein Kennwort des verwalteten Kontos, auch frühere: Wer ein Gerät aus einer alten Sicherung zurückholt, braucht das von damals. Es gibt
/// keinen Fremdschlüssel zum Gerät. Wird es entfernt, trägt der Auslöser „keep_admin_passwords“ hier Name und Kunde ein.
/// </summary>
public sealed class AdminPasswordEntity
{
    public Guid Id { get; set; }
    public Guid AgentId { get; set; }
    public string Account { get; set; } = "";
    /// <summary>Verschlüsselt, siehe <see cref="AdminPasswords.PasswordVault"/>.</summary>
    public string Secret { get; set; } = "";
    /// <summary>pending = ans Gerät geschickt, aber nicht bestätigt; current; old.</summary>
    public string State { get; set; } = "";
    public string Reason { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset? FromUtc { get; set; }
    public DateTimeOffset? ToUtc { get; set; }
    /// <summary>Warum es abgelöst wurde.</summary>
    public string? EndReason { get; set; }

    public DateTimeOffset? RemovedUtc { get; set; }
    public string? Hostname { get; set; }
    public string? SerialNumber { get; set; }
    public Guid? CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public string? SiteName { get; set; }
}
