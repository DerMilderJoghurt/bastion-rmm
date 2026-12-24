using System.Globalization;

namespace Bastion.Agent.Platform;

/// <summary>
/// Zahlen mit Komma für Texte, die in Bastion stehen. Der Agent läuft ohne Sprachdaten (InvariantGlobalization):
/// CultureInfo.GetCultureInfo("de-DE") wirft dort eine Ausnahme, und CurrentCulture ist immer die neutrale Kultur.
/// </summary>
internal static class GermanNumbers
{
    private static readonly NumberFormatInfo Format = new() { NumberDecimalSeparator = ",", NumberGroupSeparator = "." };
    public static string Text(double value, string format = "0.#") => value.ToString(format, Format);
}
