using System.Globalization;

namespace Bastion.Server;

public static class Numbers
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");
    /// <summary>„1.234“. Der Server selbst läuft ohne Sprache, „:N0“ allein ergäbe „1,234“.</summary>
    public static string De(long n) => n.ToString("N0", German);
}
