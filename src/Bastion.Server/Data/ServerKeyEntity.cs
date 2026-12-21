namespace Bastion.Server.Data;

/// <summary>Geheimer Schlüssel des Servers, verschlüsselt über ASP.NET Data Protection abgelegt.</summary>
public sealed class ServerKeyEntity
{
    public string Name { get; set; } = "";
    public string ProtectedValue { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
}
