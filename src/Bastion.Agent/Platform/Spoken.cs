using System.Globalization;

namespace Bastion.Agent.Platform;

/// <summary>Zeitspannen fürs Log und für Meldungen, so wie man sie sagt: „12 Sekunden“, „1,5 Minuten“ (ab 0.106.0).</summary>
internal static class Spoken
{
    private static readonly NumberFormatInfo Comma = new() { NumberDecimalSeparator = "," };

    public static string Time(TimeSpan span) => span.TotalSeconds switch
    {
        < 1 => "weniger als 1 Sekunde",
        < 9.95 => With(span.TotalSeconds, "0.#", "1 Sekunde", "Sekunden"),
        < 120 => With(Math.Round(span.TotalSeconds), "0", "1 Sekunde", "Sekunden"),
        < 7200 => With(span.TotalMinutes, "0.#", "1 Minute", "Minuten"),
        _ => With(span.TotalHours, "0.#", "1 Stunde", "Stunden"),
    };

    private static string With(double number, string format, string one, string many) => number.ToString(format, Comma) is var text && text == "1" ? one : $"{text} {many}";
}
