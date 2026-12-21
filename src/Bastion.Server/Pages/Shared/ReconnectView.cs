namespace Bastion.Server.Pages.Shared;

/// <summary>Daten für <c>_Reconnect.cshtml</c>: Ziel des POST, der eine neue Sitzung startet, und seine Felder.</summary>
public sealed record ReconnectView(string Title, string Action, IReadOnlyList<(string Name, string Value)> Fields);
