namespace Bastion.Server;

public static class RateLimits
{
    public const string Registration = "registration";
    public const string Login = "login";
    public const string Download = "download";
    /// <summary>KI-Programme holen Tokens (ab 0.95.0). Hinter einer Adresse des Anbieters können viele stecken.</summary>
    public const string McpToken = "mcptoken";
    /// <summary>KI-Programme melden sich als neues Programm an.</summary>
    public const string McpRegister = "mcpregister";
    /// <summary>Installations-Skripte: Hinter einer Adresse starten morgens viele Geräte zugleich, jedes fragt einmal nach.</summary>
    public const string Install = "install";
    /// <summary>Andere Programme starten Workflows über eine Webadresse.</summary>
    public const string Hook = "hook";
}
