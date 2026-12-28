using System.Text.Json;
using Bastion.Server.Languages;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Defender;

/// <summary>Alle Einstellungen für den Browser, in der Sprache des Benutzers.</summary>
public static class DefenderCatalog
{
    public static string Json() => JsonSerializer.Serialize(new
    {
        groups = DefenderSettings.Groups.Select(g => new { g.Key, g.Title, g.Text }),
        settings = DefenderSettings.All.Select(s => new { s.Key, s.Group, s.Title, s.Hint, s.Type, s.Default, s.Choices, s.Strength, s.Min, s.Max, s.Unit, s.Server, s.More }),
    }, Texts.Web);
}
