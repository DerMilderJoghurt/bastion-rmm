namespace Bastion.Server.Checks;

/// <summary>Liste der Checks auf der Seite eines Geräts oder Netzwerkgeräts (Pages/Shared/_Checks.cshtml).</summary>
/// <param name="Base">Adresse der Seite mit den Handlern „Checks“, „CheckSave“ und so weiter.</param>
/// <param name="Json">Alles, was sich auf der Seite nicht ändert.</param>
/// <param name="Network">Gemessen wird von einem anderen Gerät aus, Pakete gibt es dort nicht.</param>
/// <param name="Cloud">Microsoft 365 eines Kunden (ab 0.115.0).</param>
public sealed record ChecksPanel(string Base, string Json, bool CanEdit, bool Network, bool Cloud = false);
