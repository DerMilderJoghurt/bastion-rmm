namespace Bastion.Server.Users;

/// <summary>Einträge pro Seite, im Profil einstellbar (ab 0.45.0). wwwroot/js/paging.js bietet dieselben Werte an.</summary>
public static class PageSizes
{
    public static readonly int[] All = [25, 50, 100, 250];
    public const int Default = 25;

    public static int Clean(int value) => All.Contains(value) ? value : Default;
}
