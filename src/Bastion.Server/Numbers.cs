using System.Globalization;

namespace Bastion.Server;

public static class Numbers
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");
    /// <summary>„1.234“. Der Server selbst läuft ohne Sprache, „:N0“ allein ergäbe „1,234“.</summary>
    public static string De(long n) => n.ToString("N0", German);
    /// <summary>Eine Zahl, die auf einer Seite für sich steht, gleich in der Schreibweise des Benutzers.</summary>
    public static string Here(long n) => n.ToString("N0", CultureInfo.GetCultureInfo(Languages.Texts.Current.Language.Locale));
}
