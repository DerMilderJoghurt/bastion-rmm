namespace Bastion.Server.Api;

/// <summary>
/// „Änderungen ohne Plan erlauben“ je API-Key und je verbundenem Programm (ab 0.95.0). Seit 0.98.0 gilt der Schalter für alles, was über den MCP-Server geht: Bastion verlangt
/// dann nirgends einen Plan und fragt nicht zurück, auch nicht beim Löschen, bei Eingriffen auf Geräten und bei Skripten. Grenzen setzen die Rolle des Zugangs und
/// <see cref="McpTools.Closed"/>. Einschalten lässt er sich nur in der Oberfläche, ein Programm kann ihn sich nicht selbst geben.
/// </summary>
public static class McpDirect
{
    /// <summary>Steht im Ausweis der Anfrage, wenn der Schalter an ist.</summary>
    public const string Claim = "bastion:direct";

    public static bool Has(HttpContext http) => http.User.HasClaim(Claim, "1");
}
