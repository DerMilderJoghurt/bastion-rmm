using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Agents;

/// <summary>Software- und Dienste-Liste aus Inventar oder Live-Abfrage kürzen und als JSON speichern.</summary>
public static class SoftwareStore
{
    public const int MaxEntries = 5000;

    public static string Serialize(IEnumerable<SoftwareDto> list)
        => JsonSerializer.Serialize(list.Take(MaxEntries).Select(s => s with
        {
            Id = Clip(s.Id, 300)!, Name = Clip(s.Name, 200)!, Version = Clip(s.Version, 64), Publisher = Clip(s.Publisher, 200),
            Location = Clip(s.Location, 260), Source = Clip(s.Source, 8)!, Scope = Clip(s.Scope, 8)!, User = Clip(s.User, 64),
        }).ToList(), JsonSerializerOptions.Web);

    public static string Serialize(IEnumerable<ServiceDto> list)
        => JsonSerializer.Serialize(list.Take(MaxEntries).Select(s => s with
        {
            Name = Clip(s.Name, 256)!, DisplayName = Clip(s.DisplayName, 256)!, Status = Clip(s.Status, 16)!,
            StartType = Clip(s.StartType, 16)!, Description = Clip(s.Description, 400),
        }).ToList(), JsonSerializerOptions.Web);

    private static string? Clip(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}
