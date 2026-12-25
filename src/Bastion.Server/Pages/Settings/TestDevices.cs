namespace Bastion.Server.Pages.Settings;

/// <summary>Dialog „Testgeräte“, gemeinsam für „Agent-Version“ und „Zusatzprogramme“.</summary>
/// <param name="Title">Davor steht die Version, die agent-version.js einsetzt.</param>
public sealed record TestDevices(string Page, string Title, string Hint, IReadOnlyList<TestDevices.Row> Devices)
{
    public sealed record Row(Guid Id, string Name, string? Customer, string Detail, bool Online);
}
