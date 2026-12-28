using Bastion.Shared.Contracts;

namespace Bastion.Agent.Roles;

/// <summary>Ein geprüfter Auftrag an einen Dienst.</summary>
/// <param name="Values">Nur Angaben aus der Beschreibung, nach <see cref="ServiceRules.Check"/>.</param>
internal sealed record RoleOrder(ServiceOp Op, IReadOnlyList<string> Ids, IReadOnlyDictionary<string, string> Values, string By);

/// <summary>Was ein Auftrag ergeben hat.</summary>
/// <param name="State">Neuer Stand, null = <see cref="RoleServices"/> liest ihn selbst.</param>
/// <param name="Failed">Zeilen, bei denen es nicht ging: id → Grund.</param>
internal sealed record RoleResult(string? Message = null, ServiceStateDto? State = null, Dictionary<string, object?>? Facts = null, List<Dictionary<string, object?>>? Rows = null, Dictionary<string, string>? Failed = null);

/// <summary>Liest und ändert einen Dienst aus <see cref="ServerServices"/> auf diesem Gerät.</summary>
internal interface IRoleService
{
    ServerService Service { get; }
    /// <summary>Gibt es den Dienst hier? Muss schnell gehen, der Agent fragt bei jedem Inventar.</summary>
    bool Here();
    /// <exception cref="InvalidOperationException">Der Stand ließ sich gar nicht lesen. Fehlt nur ein Teil, steht der Grund in <see cref="ServiceStateDto.Errors"/>.</exception>
    Task<ServiceStateDto> ReadAsync();
    /// <exception cref="InvalidOperationException">Der Auftrag ging nicht, die Meldung sagt warum.</exception>
    Task<RoleResult> RunAsync(RoleOrder order);
}
