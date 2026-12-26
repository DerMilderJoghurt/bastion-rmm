namespace Bastion.Server.Data;

/// <summary>
/// Vorlage für eine Zuweisung oder ein Check-Paket (ab 0.83.0). Mitgelieferte stehen im Programm. Eine Zeile gibt es dafür erst, wenn sie jemand geändert oder
/// gelöscht hat, deshalb überschreibt ein Update von Bastion nichts davon.
/// </summary>
public sealed class TemplateEntity
{
    public Guid Id { get; set; }
    /// <summary>assignment oder package.</summary>
    public string Kind { get; set; } = "";
    /// <summary>Gehört zu dieser mitgelieferten Vorlage, null = eigene.</summary>
    public string? BuiltIn { get; set; }
    public string Name { get; set; } = "";
    public string Hint { get; set; } = "";
    /// <summary>Stand des Editors, siehe <see cref="Assignments.AssignmentState"/> und <see cref="Checks.CheckPackageState"/>.</summary>
    public string Json { get; set; } = "{}";
    /// <summary>Mitgelieferte Vorlage, die gelöscht wurde.</summary>
    public bool Gone { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; }
    public string UpdatedBy { get; set; } = "";
}
