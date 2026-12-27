namespace Bastion.Server.Data;

/// <summary>Was Vorlagen für OPNsense und MikroTik gemeinsam haben (ab 0.97.2).</summary>
public interface IRunTemplateEntity
{
    Guid Id { get; set; }
    string Name { get; set; }
    string Description { get; set; }
    /// <summary>Einträge oder Befehle.</summary>
    string Body { get; set; }
    /// <summary>Mitgelieferte Vorlage, die gelöscht wurde.</summary>
    bool Gone { get; set; }
    DateTimeOffset UpdatedUtc { get; set; }
    string? UpdatedBy { get; set; }
}
