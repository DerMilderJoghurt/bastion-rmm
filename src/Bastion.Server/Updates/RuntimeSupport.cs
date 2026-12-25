using System.Globalization;

namespace Bastion.Server.Updates;

/// <summary>
/// Wie lange .NET, Java, Visual C++, PowerShell und Python noch Updates bekommen (ab 0.78.0). Der Agent meldet nur, was installiert ist,
/// die Termine stehen hier und werden mit jeder Version gepflegt.
/// <para>
/// Quellen, Stand 25.12.2026: Microsoft „.NET Support Policy“, „PowerShell Support Lifecycle“, „.NET Framework Lifecycle“ und „Latest supported
/// Visual C++ Redistributable“; Oracle Java SE Support Roadmap, Eclipse Temurin, Microsoft Build of OpenJDK, Amazon Corretto, Azul Zulu; Python Developer’s Guide.
/// </para>
/// </summary>
public static class RuntimeSupport
{
    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    /// <summary>null als Ende: wird unterstützt, ein Datum steht nicht fest.</summary>
    private static readonly Dictionary<string, Dictionary<string, DateOnly?>> Ends = new()
    {
        ["dotnet"] = new()
        {
            ["11"] = D(2028, 11, 14), ["10"] = D(2028, 11, 14), ["9"] = D(2026, 11, 10), ["8"] = D(2026, 11, 10), ["7"] = D(2024, 5, 14), ["6"] = D(2024, 11, 12), ["5"] = D(2022, 5, 10),
            ["3.1"] = D(2022, 12, 13), ["3.0"] = D(2020, 3, 3), ["2.2"] = D(2019, 12, 23), ["2.1"] = D(2021, 8, 21), ["2.0"] = D(2018, 10, 1), ["1.1"] = D(2019, 6, 27), ["1.0"] = D(2019, 6, 27),
        },
        ["netfx"] = new()
        {
            ["4.8.1"] = null, ["4.8"] = null, ["4.7.2"] = null, ["4.7.1"] = null, ["4.7"] = null, ["4.6.2"] = D(2027, 1, 12), ["4.6.1"] = D(2022, 4, 26), ["4.6"] = D(2022, 4, 26), ["4.5.2"] = D(2022, 4, 26),
            ["4.5.1"] = D(2016, 1, 12), ["4.5"] = D(2016, 1, 12), ["3.5"] = D(2029, 1, 9),
        },
        ["pwsh"] = new()
        {
            ["7.6"] = D(2028, 11, 14), ["7.5"] = D(2026, 11, 10), ["7.4"] = D(2026, 11, 10), ["7.3"] = D(2024, 5, 8), ["7.2"] = D(2024, 11, 8), ["7.1"] = D(2022, 5, 8), ["7.0"] = D(2022, 12, 3),
            ["6.2"] = D(2020, 9, 4), ["6.1"] = D(2019, 9, 28), ["6.0"] = D(2019, 2, 13),
        },
        ["winps"] = new() { ["5.1"] = null, ["5.0"] = D(2016, 8, 2), ["4.0"] = D(2023, 10, 10), ["3.0"] = D(2023, 10, 10), ["2.0"] = D(2020, 1, 14) },
        ["python"] = new()
        {
            ["3.15"] = D(2031, 10, 31), ["3.14"] = D(2030, 10, 31), ["3.13"] = D(2029, 10, 31), ["3.12"] = D(2028, 10, 31), ["3.11"] = D(2027, 10, 31), ["3.10"] = D(2026, 10, 1), ["3.9"] = D(2025, 10, 31), ["3.8"] = D(2024, 10, 7),
            ["3.7"] = D(2023, 6, 27), ["3.6"] = D(2021, 12, 23), ["3.5"] = D(2020, 9, 30), ["3.4"] = D(2019, 3, 18), ["3.3"] = D(2017, 9, 29), ["2.7"] = D(2020, 1, 1),
        },
        ["oracle"] = new()
        {
            ["27"] = D(2027, 3, 31), ["26"] = D(2026, 9, 18), ["25"] = D(2030, 9, 30), ["24"] = D(2025, 9, 16), ["23"] = D(2025, 3, 18), ["22"] = D(2024, 9, 17), ["21"] = D(2028, 9, 30), ["20"] = D(2023, 9, 19), ["19"] = D(2023, 3, 21),
            ["18"] = D(2022, 9, 20), ["17"] = D(2026, 9, 30), ["11"] = D(2023, 9, 30), ["10"] = D(2018, 9, 25), ["9"] = D(2018, 3, 20), ["8"] = D(2022, 3, 31), ["7"] = D(2019, 7, 31), ["6"] = D(2018, 12, 31),
        },
        ["temurin"] = new() { ["27"] = D(2027, 3, 9), ["26"] = D(2026, 9, 22), ["25"] = D(2033, 9, 30), ["24"] = D(2025, 9, 22), ["23"] = D(2025, 3, 18), ["22"] = D(2024, 9, 17), ["21"] = D(2031, 9, 30), ["20"] = D(2023, 9, 19), ["19"] = D(2023, 3, 31), ["18"] = D(2022, 9, 30), ["17"] = D(2029, 1, 31), ["16"] = D(2021, 9, 30), ["11"] = D(2032, 1, 31), ["8"] = D(2032, 12, 31) },
        ["msjdk"] = new() { ["25"] = D(2030, 9, 30), ["21"] = D(2028, 9, 30), ["17"] = D(2027, 9, 30), ["11"] = D(2027, 9, 30) },
        ["corretto"] = new() { ["27"] = D(2027, 4, 30), ["26"] = D(2026, 10, 31), ["25"] = D(2032, 10, 31), ["24"] = D(2025, 10, 31), ["23"] = D(2025, 4, 30), ["22"] = D(2024, 10, 15), ["21"] = D(2030, 10, 31), ["20"] = D(2023, 10, 17), ["17"] = D(2029, 10, 31), ["11"] = D(2032, 1, 31), ["8"] = D(2030, 12, 31) },
        ["zulu"] = new() { ["27"] = D(2027, 3, 31), ["26"] = D(2026, 9, 30), ["25"] = D(2033, 9, 30), ["24"] = D(2025, 9, 16), ["23"] = D(2025, 3, 18), ["22"] = D(2024, 9, 17), ["21"] = D(2031, 9, 30), ["17"] = D(2029, 9, 30), ["11"] = D(2032, 1, 31), ["8"] = D(2030, 12, 31), ["7"] = D(2022, 7, 31), ["6"] = D(2018, 12, 31) },
        // Bei 14.x richtet sich das Ende nach dem Visual Studio, aus dem die Fassung stammt, siehe VisualC.
        ["vcredist"] = new() { ["12"] = D(2024, 4, 9), ["11"] = D(2023, 1, 10), ["10"] = D(2020, 7, 14), ["9"] = D(2018, 4, 10), ["8"] = D(2016, 4, 12) },
    };

    /// <returns>false = dazu kennt Bastion kein Datum.</returns>
    internal static bool TryEnd(string product, string cycle, out DateOnly? end)
    {
        end = null;
        return product == "vcredist" && VisualC(cycle, out end) || Ends.TryGetValue(product, out var known) && known.TryGetValue(cycle, out end);
    }

    private static bool VisualC(string cycle, out DateOnly? end)
    {
        end = null;
        if (!cycle.StartsWith("14.", StringComparison.Ordinal) || !int.TryParse(cycle[3..], NumberStyles.None, CultureInfo.InvariantCulture, out var minor)) return false;
        end = minor switch { < 10 => D(2025, 10, 14), < 20 => D(2027, 4, 13), < 30 => D(2029, 4, 10), < 50 => D(2032, 1, 13), _ => null };
        return true;
    }

    /// <summary>Ergänzt Stand, Farbe, Ende und Hinweis in einer Zeile des Bereichs „Laufzeitumgebungen“.</summary>
    public static void Rate(Dictionary<string, object> row, DateOnly today)
    {
        void Set(string state, string? tone, string? note) { row["state"] = state; if (tone is not null) row["tone"] = tone; if (note is not null) row["note"] = note; }
        var (product, cycle) = (row.GetValueOrDefault("product")?.ToString() ?? "", row.GetValueOrDefault("cycle")?.ToString() ?? "");
        // Distributionen und Windows pflegen ihre eigenen Pakete über das Ende beim Hersteller hinaus.
        if (row.GetValueOrDefault("system")?.ToString() == "1") { Set("Über das Betriebssystem", null, "Updates kommen mit dem Betriebssystem, solange es selbst unterstützt wird."); return; }
        if (!TryEnd(product, cycle, out var end)) { Set("Unbekannt", null, "Zu dieser Ausgabe kennt Bastion kein Datum."); return; }
        if (end is not { } last) { Set("Unterstützt", "ok", "Ein Ende steht noch nicht fest."); return; }
        var days = last.DayNumber - today.DayNumber;
        row["end"] = new DateTimeOffset(last.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero).ToUnixTimeMilliseconds();
        Set(days < 0 ? "Abgelaufen" : days <= OsSupport.SoonDays ? "Endet bald" : "Unterstützt", days < 0 ? "bad" : days <= OsSupport.SoonDays ? "warn" : "ok", product == "oracle" ? "Ohne den kostenpflichtigen längeren Support von Oracle." : null);
    }
}
