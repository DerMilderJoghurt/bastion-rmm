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

    // Ab 0.70.1, nur beim eigenen Konto
    /// <summary>SID bzw. Benutzernummer. Damit findet der Agent sein Konto auch nach einer Neuinstallation des Agents wieder.</summary>
    public string? Identity { get; set; }
    /// <summary>Der gewünschte Name, zu dem das Gerät das Konto nicht umbenennen konnte. <see cref="Note"/> sagt, warum.</summary>
    public string? KeptFor { get; set; }
    public string? Note { get; set; }
    /// <summary>Welche Einstellung das Gerät zuletzt übernommen hat, siehe <see cref="AdminPasswords.AdminPasswordService.AccessKey"/>.</summary>
    public string Access { get; set; } = "";
    /// <summary>null = das Gerät hat dazu noch nichts gemeldet.</summary>
    public bool? Active { get; set; }
    public bool Hidden { get; set; }
    /// <summary>Die Zeit ist um, es ist aber noch jemand angemeldet.</summary>
    public bool Closing { get; set; }
    public string? AccessProblem { get; set; }
    /// <summary>Bis dahin hat jemand das Konto freigegeben.</summary>
    public DateTimeOffset? OpenUntilUtc { get; set; }
    /// <summary>So lange gilt das Kennwort noch als angesehen, weil das Fenster offen ist.</summary>
    public DateTimeOffset? HeldUntilUtc { get; set; }
}

/// <summary>Wer ein Kennwort wann und warum angesehen hat (ab 0.70.1). Verschwindet mit dem Kennwort, im Activity Feed bleibt es stehen.</summary>
public sealed class AdminPasswordViewEntity
{
    public long Id { get; set; }
    public Guid PasswordId { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    public string By { get; set; } = "";
    public string Reason { get; set; } = "";
    public bool Copied { get; set; }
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
