namespace Bastion.Server.Data;

/// <summary>
/// KI-Befehl (ab 0.96.0): ein fertiges Skript je Betriebssystem, das Techniker am Gerät starten und KI-Programme nur dann sehen, wenn es für sie freigegeben ist.
/// </summary>
public sealed class AiCommandEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>„powershell“ oder „cmd“, siehe <see cref="Shared.Contracts.ScriptShells"/>.</summary>
    public string WindowsShell { get; set; } = Shared.Contracts.ScriptShells.PowerShell;
    /// <summary>Leer = gibt es für dieses Betriebssystem nicht.</summary>
    public string WindowsScript { get; set; } = "";
    public string LinuxScript { get; set; } = "";
    public string MacScript { get; set; } = "";
    /// <summary>„KI-Freigabe“. Setzen kann sie nur ein Mensch in der Oberfläche.</summary>
    public bool AiAllowed { get; set; }
    /// <summary>„Ändert etwas“: Ein KI-Programm braucht dafür einen Plan, außer sein Zugang darf ohne ändern. false = „Nur lesen“, das läuft sofort.</summary>
    public bool Changes { get; set; } = true;
    /// <summary>Danach bricht der Agent das Skript ab.</summary>
    public int Seconds { get; set; } = Shared.Contracts.ScriptResultDto.DefaultSeconds;
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; }
    public string UpdatedBy { get; set; } = "";
}

/// <summary>Eine Ausführung auf einem Gerät mit ihrer Ausgabe. Skript und Name stehen mit drin, damit sie auch nach einer Änderung stimmen.</summary>
public sealed class AiCommandRunEntity
{
    /// <summary>Zugleich die Auftragsnummer im Activity Feed.</summary>
    public Guid Id { get; set; }
    /// <summary>null = eigenes Skript eines KI-Programms, oder den Befehl gibt es nicht mehr.</summary>
    public Guid? CommandId { get; set; }
    public Guid AgentId { get; set; }
    public string Name { get; set; } = "";
    public string Shell { get; set; } = "";
    public string Script { get; set; } = "";
    public bool Changes { get; set; }
    /// <summary>Kam über die API oder den MCP-Server.</summary>
    public bool ByKey { get; set; }
    public string Actor { get; set; } = "";
    public int Seconds { get; set; }
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset? FinishedUtc { get; set; }
    public int? ExitCode { get; set; }
    public string Output { get; set; } = "";
    public string Errors { get; set; } = "";
    /// <summary>Warum das Skript nicht oder nicht zu Ende lief.</summary>
    public string? Problem { get; set; }
    public long Milliseconds { get; set; }
    public bool TimedOut { get; set; }
    public bool Truncated { get; set; }
}
