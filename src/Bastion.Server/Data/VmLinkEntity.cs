namespace Bastion.Server.Data;

/// <summary>Von Hand gewählte VM eines Geräts (ab 0.76.1). Ohne Eintrag erkennt Bastion die VM selbst, siehe <see cref="Virtual.VmLinks"/>.</summary>
public sealed class VmLinkEntity
{
    public Guid AgentId { get; set; }
    /// <summary>Host, auf dem die VM beim Speichern lag. Zieht sie um, findet Bastion sie über <see cref="GuestId"/> wieder.</summary>
    public Guid? HostId { get; set; }
    /// <summary>hyperv oder proxmox; leer = ausdrücklich keine Verknüpfung.</summary>
    public string Kind { get; set; } = "";
    /// <summary>VM-Kennung in Hyper-V bzw. „qemu/101“.</summary>
    public string GuestId { get; set; } = "";
    public string GuestName { get; set; } = "";
}

/// <summary>Diese VM braucht kein Backup (ab 0.114.0), siehe <see cref="Backups.VmBackups"/>.</summary>
public sealed class VmBackupExemptEntity
{
    public Guid Id { get; set; }
    public Guid? CustomerId { get; set; }
    /// <summary>Host beim Ausblenden. Nach einem Umzug zählt der Name.</summary>
    public Guid HostId { get; set; }
    public string Kind { get; set; } = "";
    public string GuestId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Reason { get; set; } = "";
    public string By { get; set; } = "";
    public DateTimeOffset AtUtc { get; set; }
}
