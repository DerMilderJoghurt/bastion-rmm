namespace Bastion.Server.Commands;

/// <summary>Was der MCP-Server vor dem Start festgestellt hat. Der Handler prüft es noch einmal, falls sich der Befehl inzwischen geändert hat.</summary>
/// <param name="Stamp">Stempel des Skripts, das der Benutzer gesehen hat oder das als „Nur lesen“ sofort laufen darf.</param>
/// <param name="Confirmed">Kommt aus einem Plan, dem der Benutzer zugestimmt hat, oder von einem Zugang, der ohne Plan ändern darf.</param>
public sealed record CommandGuard(string Stamp, bool Confirmed)
{
    public static CommandGuard? Of(HttpContext http) => http.Items[typeof(CommandGuard)] as CommandGuard;
    public static void Set(HttpContext http, CommandGuard? guard) => http.Items[typeof(CommandGuard)] = guard;
}
