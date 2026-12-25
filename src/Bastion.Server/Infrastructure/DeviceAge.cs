using System.Globalization;
using System.Text.RegularExpressions;

namespace Bastion.Server.Infrastructure;

/// <summary>
/// Geschätztes Alter eines Geräts (ab 0.78.0). Kein Hersteller nennt ein Kaufdatum, aber der Prozessor verrät, ab wann es das Gerät geben konnte,
/// und das BIOS-Datum, wann es spätestens da war. Ein BIOS-Update macht das BIOS-Datum jünger, deshalb zählt vor allem der Prozessor.
/// </summary>
/// <param name="Year">Vermutliches Baujahr.</param>
/// <param name="Source">Woraus sich das ergibt.</param>
public sealed partial record DeviceAge(int Year, int Years, string Source)
{
    /// <summary>Ab so vielen Jahren gilt ein Gerät als „bald austauschen“ und als „austauschen“.</summary>
    public const int SoonYears = 5, OldYears = 7;

    public string State => Years >= OldYears ? "Austauschen" : Years >= SoonYears ? "Bald austauschen" : "In Ordnung";
    public string Tone => Years >= OldYears ? "bad" : Years >= SoonYears ? "warn" : "ok";
    /// <summary>Für die Geräteseite, z. B. „etwa 5 Jahre (Baujahr um 2021)“.</summary>
    public string Text => Years switch { <= 0 => $"weniger als 1 Jahr (Baujahr um {Year})", 1 => $"etwa 1 Jahr (Baujahr um {Year})", _ => $"etwa {Years} Jahre (Baujahr um {Year})" };

    [GeneratedRegex(@"\b(20[0-3]\d)\b")] private static partial Regex ModelYear();

    /// <returns>null, wenn weder Prozessor noch BIOS etwas verraten.</returns>
    public static DeviceAge? Of(string? cpu, string? bios, string? model, DateOnly today)
    {
        // Apple nennt das Jahr im Namen des Modells.
        if (cpu?.StartsWith("Apple", StringComparison.Ordinal) == true && model is not null && ModelYear().Match(model) is { Success: true } named) return Make(int.Parse(named.Value, CultureInfo.InvariantCulture), "Modell");
        var firmware = DateTime.TryParse(bios, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date.Year >= 2000 && date.Year <= today.Year ? date.Year : (int?)null;
        return (CpuYear(cpu), firmware) switch
        {
            // Geräte kommen meist bis zu einem Jahr nach ihrem Prozessor in den Handel.
            ({ } c, { } b) => Make(Math.Clamp(b, c, c + 1), "Prozessor und BIOS"),
            ({ } c, null) => Make(c, "Prozessor"),
            (null, { } b) => Make(b, "BIOS"),
            _ => null,
        };
        DeviceAge Make(int year, string source) => new(year, Math.Max(0, today.Year - year), source);
    }

    [GeneratedRegex(@"\bi[3579]-(\d{3,5})([A-Z]*\d*)", RegexOptions.IgnoreCase)] private static partial Regex Core();
    [GeneratedRegex(@"\b(Ultra )?[3579] (?:Pro )?([123])\d\d[A-Z]*\b", RegexOptions.IgnoreCase)] private static partial Regex CoreNew();
    [GeneratedRegex(@"\bE([357])-\d{4}[A-Z]*(?: ?v(\d))?", RegexOptions.IgnoreCase)] private static partial Regex XeonOld();
    [GeneratedRegex(@"\b(?:Bronze|Silver|Gold|Platinum) (\d)(\d)\d\d", RegexOptions.IgnoreCase)] private static partial Regex XeonScalable();
    [GeneratedRegex(@"\b[EW]-?(\d)(\d)\d\d", RegexOptions.IgnoreCase)] private static partial Regex XeonSmall();
    [GeneratedRegex(@"\bRyzen(?: Threadripper)? (?:\d )?(?:PRO )?(\d)\d{3}", RegexOptions.IgnoreCase)] private static partial Regex Ryzen();
    [GeneratedRegex(@"\bEPYC (\d)[0-9A-Z]{2}(\d)", RegexOptions.IgnoreCase)] private static partial Regex Epyc();
    [GeneratedRegex(@"\bApple M(\d)( Pro| Max| Ultra)?", RegexOptions.IgnoreCase)] private static partial Regex Apple();
    [GeneratedRegex(@"\b([NJG])(\d)(\d)?\d\d\b", RegexOptions.IgnoreCase)] private static partial Regex Small();

    /// <summary>Jahr, in dem der Prozessor auf den Markt kam. null = unbekannt, dann rät Bastion nicht.</summary>
    internal static int? CpuYear(string? cpu)
    {
        if (string.IsNullOrWhiteSpace(cpu)) return null;
        cpu = cpu.Replace("(R)", "", StringComparison.OrdinalIgnoreCase).Replace("(TM)", "", StringComparison.OrdinalIgnoreCase);
        static int N(Group g) => int.Parse(g.Value, CultureInfo.InvariantCulture);
        if (Core().Match(cpu) is { Success: true } core)
        {
            var digits = core.Groups[1].Value;
            // „i5-1135G7“ ist die 11. Generation: Dort folgen auf die Generation nur zwei Stellen und ein G.
            var generation = digits.Length == 5 ? N(core.Groups[1]) / 1000 : digits.Length == 3 ? 1 : core.Groups[2].Value.StartsWith('G') || digits[0] == '1' ? N(core.Groups[1]) / 100 : digits[0] - '0';
            return generation switch { 1 => 2010, 2 => 2011, 3 => 2012, 4 => 2013, 5 => 2015, 6 => 2015, 7 => 2017, 8 => 2018, 9 => 2019, 10 => 2020, 11 => 2021, 12 => 2022, 13 => 2023, 14 => 2024, _ => null };
        }
        if (cpu.Contains("Core2", StringComparison.OrdinalIgnoreCase) || cpu.Contains("Core 2", StringComparison.OrdinalIgnoreCase)) return 2008;
        if (cpu.Contains("Intel", StringComparison.OrdinalIgnoreCase) && cpu.Contains("Core", StringComparison.OrdinalIgnoreCase) && CoreNew().Match(cpu) is { Success: true } now) return 2023 + N(now.Groups[2]);
        if (cpu.Contains("Xeon", StringComparison.OrdinalIgnoreCase))
        {
            if (XeonOld().Match(cpu) is { Success: true } old)
            {
                var v = old.Groups[2].Success ? N(old.Groups[2]) : 1;
                return old.Groups[1].Value == "3" ? v switch { 1 => 2011, 2 => 2012, 3 => 2013, 4 or 5 => 2015, _ => 2017 } : v switch { 1 => 2012, 2 => 2013, 3 => 2014, _ => 2016 };
            }
            if (XeonScalable().Match(cpu) is { Success: true } scalable) return N(scalable.Groups[2]) switch { 1 => 2017, 2 => 2019, 3 => 2021, 4 => 2023, 5 => 2024, 7 => 2024, _ => null };
            if (XeonSmall().Match(cpu) is { Success: true } small) return N(small.Groups[2]) switch { 1 => 2018, 2 => 2019, 3 => 2021, 4 => 2023, _ => null };
            return null;
        }
        if (cpu.Contains("Ryzen AI", StringComparison.OrdinalIgnoreCase)) return 2025;
        if (Ryzen().Match(cpu) is { Success: true } ryzen) return N(ryzen.Groups[1]) switch { 1 => 2017, 2 => 2018, 3 => 2019, 4 => 2020, 5 => 2021, 6 => 2022, 7 => 2023, 8 => 2024, 9 => 2025, _ => null };
        if (Epyc().Match(cpu) is { Success: true } epyc) return (N(epyc.Groups[1]), N(epyc.Groups[2])) switch { (7, 1) => 2017, (7, 2) => 2019, (7, 3) => 2021, (8 or 9, 4) => 2023, (4, 4) => 2024, (9, 5) => 2025, (4, 5) => 2025, _ => null };
        if (Apple().Match(cpu) is { Success: true } apple) return N(apple.Groups[1]) switch { 1 => apple.Groups[2].Success ? 2021 : 2020, 2 => 2022, 3 => 2023, 4 => 2024, 5 => 2025, _ => null };
        if (cpu.Contains("Snapdragon", StringComparison.OrdinalIgnoreCase) && cpu.Contains(" X", StringComparison.Ordinal)) return 2024;
        if (Regex.IsMatch(cpu, @"\bN(95|97|100|200|305)\b")) return 2023;
        if (Regex.IsMatch(cpu, @"\bN(150|250|350|355)\b")) return 2025;
        if ((cpu.Contains("Celeron", StringComparison.OrdinalIgnoreCase) || cpu.Contains("Pentium", StringComparison.OrdinalIgnoreCase)) && Small().Match(cpu) is { Success: true } tiny)
            return (tiny.Groups[1].Value.ToUpperInvariant(), N(tiny.Groups[2])) switch { ("G", 4) => 2016, ("G", 5) => 2018, ("G", 6) => 2020, ("G", 7) => 2022, ("G", 3) => 2014, ("N" or "J", 3) => 2016, ("N" or "J", 4) => 2019, ("N" or "J", 5) => 2018, ("N", 6) => 2021, _ => null };
        return null;
    }
}
