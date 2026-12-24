namespace Bastion.Server;

public static class RateLimits
{
    public const string Registration = "registration";
    public const string Login = "login";
    public const string Download = "download";
    /// <summary>Installations-Skripte: Hinter einer Adresse starten morgens viele Geräte zugleich, jedes fragt einmal nach.</summary>
    public const string Install = "install";
}
