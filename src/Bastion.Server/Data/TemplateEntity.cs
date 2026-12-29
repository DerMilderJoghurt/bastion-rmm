namespace Bastion.Server.Data;

/// <summary>
/// Vorlage für eine Zuweisung, ein Check-Paket (ab 0.83.0) oder einen KI-Befehl (ab 0.97.2). Mitgelieferte stehen im Programm. Eine Zeile gibt es dafür erst, wenn sie jemand geändert oder
/// gelöscht hat, deshalb überschreibt ein Update von Bastion nichts davon.
/// </summary>
public sealed class TemplateEntity
{
    public Guid Id { get; set; }
    /// <summary>assignment, package, command oder message (Text für eine Nachricht an Benutzer, ab 0.111.0, ohne Eintrag auf der Seite „Vorlagen“).</summary>
    public string Kind { get; set; } = "";
    /// <summary>Gehört zu dieser mitgelieferten Vorlage, null = eigene.</summary>
    public string? BuiltIn { get; set; }
    public string Name { get; set; } = "";
    public string Hint { get; set; } = "";
    /// <summary>Stand des Editors, siehe <see cref="Assignments.AssignmentState"/>, <see cref="Checks.CheckPackageState"/> und <see cref="Commands.AiCommandInput"/>.</summary>
    public string Json { get; set; } = "{}";
    /// <summary>Mitgelieferte Vorlage, die gelöscht wurde.</summary>
    public bool Gone { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; }
    public string UpdatedBy { get; set; } = "";
}
