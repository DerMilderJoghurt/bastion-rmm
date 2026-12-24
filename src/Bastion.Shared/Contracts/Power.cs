namespace Bastion.Shared.Contracts;

/// <summary>Energieeinstellungen ändern (ab 0.79.0). Was nicht dabei ist, bleibt, wie es ist.</summary>
/// <param name="Plan">Kennung eines vorhandenen Plans oder ein Name aus <see cref="PowerRules.Plans"/>.</param>
/// <param name="Reset">Erst alle Werte des Plans auf den Auslieferungszustand, danach <paramref name="Values"/>.</param>
/// <param name="Values">Schlüssel aus <see cref="PowerRules.Settings"/>, bei getrennten Werten mit „_ac“ (Netzbetrieb) oder „_dc“ (Akku) am Ende. Zeiten in Sekunden, 0 = nie.</param>
public sealed record PowerOrder(string? Plan, bool Reset, Dictionary<string, int>? Values);

/// <param name="Kind">time, action oder switch.</param>
/// <param name="Split">Für Netzbetrieb und Akku getrennt.</param>
public sealed record PowerSetting(string Key, string Title, string Kind, bool Split);

public static class PowerRules
{
    public const string Area = "sys.power";
    /// <summary>Windows nimmt mehr, sinnvoll ist es nicht.</summary>
    public const int MaxSeconds = 24 * 3600;

    public static readonly IReadOnlyList<PowerSetting> Settings =
    [
        new("screen", "Bildschirm ausschalten", "time", true), new("sleep", "Energie sparen", "time", true), new("hibernate", "Ruhezustand", "time", true),
        new("button", "Netzschalter", "action", true), new("sleepbutton", "Energiespartaste", "action", true), new("lid", "Zuklappen", "action", true),
        new("hibernation", "Ruhezustand möglich", "switch", false), new("fast", "Schnellstart", "switch", false),
        new("menusleep", "„Energie sparen“ im Energiemenü", "switch", false), new("menuhibernate", "„Ruhezustand“ im Energiemenü", "switch", false), new("menulock", "„Sperren“ im Profilmenü", "switch", false),
    ];

    /// <summary>Pläne, die Windows mitbringt. Die Namen gehen auch bei mehreren Geräten auf einmal, Linux kennt drei davon.</summary>
    public static readonly IReadOnlyDictionary<string, (string Id, string Title, string? Linux)> Plans = new Dictionary<string, (string, string, string?)>
    {
        ["balanced"] = ("381b4222-f694-41f0-9685-ff5bb260df2e", "Ausbalanciert", "balanced"), ["high"] = ("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", "Höchstleistung", "performance"),
        ["saver"] = ("a1841308-3541-4fab-bc81-f71556f20b4a", "Energiesparmodus", "power-saver"), ["ultimate"] = ("e9a42b02-d5df-448d-aa00-03f14749eb61", "Ultimative Leistung", null),
    };

    /// <summary>Zustände von Tasten und Deckel. „Sperren“ gibt es nur unter Linux, „Bildschirm ausschalten“ nur unter Windows.</summary>
    public static string Action(int value) => value switch { 0 => "Nichts unternehmen", 1 => "Energie sparen", 2 => "Ruhezustand", 3 => "Herunterfahren", 4 => "Bildschirm ausschalten", 5 => "Sperren", _ => "Unbekannt" };

    public static string Time(int seconds)
    {
        if (seconds <= 0) return "Nie";
        var (h, m, s) = (seconds / 3600, seconds % 3600 / 60, seconds % 60);
        return string.Join(" ", new[] { h > 0 ? $"{h} Std." : "", m > 0 ? $"{m} Min." : "", s > 0 ? $"{s} Sek." : "" }.Where(p => p.Length > 0));
    }

    public static string Format(PowerSetting setting, int value) => setting.Kind switch { "time" => Time(value), "action" => Action(value), _ => value != 0 ? "Ein" : "Aus" };

    /// <summary>Schlüssel eines Werts zerlegen, null = kennt Bastion nicht.</summary>
    public static (PowerSetting Setting, bool Battery)? Find(string key)
    {
        var battery = key.EndsWith("_dc", StringComparison.Ordinal);
        var name = battery || key.EndsWith("_ac", StringComparison.Ordinal) ? key[..^3] : key;
        return Settings.FirstOrDefault(s => s.Key == name && s.Split == (name != key)) is { } setting ? (setting, battery) : null;
    }

    /// <summary>Ein Wert für die Tabelle: „10 Min.“ oder, wenn er sich unterscheidet, „Netz 30 Min., Akku 5 Min.“</summary>
    public static string? Text(PowerSetting setting, IReadOnlyDictionary<string, int> values)
    {
        if (!setting.Split) return values.TryGetValue(setting.Key, out var one) ? Format(setting, one) : null;
        var (hasAc, hasDc) = (values.TryGetValue(setting.Key + "_ac", out var ac), values.TryGetValue(setting.Key + "_dc", out var dc));
        return hasAc && hasDc && ac != dc ? $"Netz: {Format(setting, ac)}, Akku: {Format(setting, dc)}" : hasAc ? Format(setting, ac) : hasDc ? Format(setting, dc) : null;
    }

    public static string? Error(PowerOrder order)
    {
        if (order.Plan is { } plan && !Plans.ContainsKey(plan) && (plan.Length is 0 or > 64 || !plan.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))) return "Diesen Energiesparplan kennt Bastion nicht.";
        if (order.Plan is null && !order.Reset && order.Values is not { Count: > 0 }) return "Es gibt nichts zu ändern.";
        foreach (var (key, value) in order.Values ?? [])
        {
            if (Find(key) is not { } found) return "Diese Einstellung kennt Bastion nicht.";
            var max = found.Setting.Kind switch { "time" => MaxSeconds, "action" => 5, _ => 1 };
            if (value < 0 || value > max) return $"{found.Setting.Title}: Der Wert ist nicht erlaubt.";
            if (key.StartsWith("lid_", StringComparison.Ordinal) && value == 4) return "Zuklappen: Der Bildschirm ist dann ohnehin aus.";
        }
        return null;
    }

    /// <summary>Für den Activity Feed und die vorgemerkten Aufträge.</summary>
    public static string Describe(PowerOrder order, string? planName = null)
    {
        var parts = new List<string>();
        if (order.Plan is { } plan) parts.Add("Plan: " + (Plans.TryGetValue(plan, out var known) ? known.Title : Plans.Values.FirstOrDefault(p => p.Id.Equals(plan, StringComparison.OrdinalIgnoreCase)).Title ?? planName ?? plan));
        if (order.Reset) parts.Add("Plan zurückgesetzt");
        foreach (var setting in Settings)
            if (Text(setting, order.Values ?? []) is { } text)
            {
                var only = !setting.Split || order.Values!.ContainsKey(setting.Key + "_ac") && order.Values.ContainsKey(setting.Key + "_dc") ? "" : order.Values!.ContainsKey(setting.Key + "_ac") ? " (Netzbetrieb)" : " (Akku)";
                parts.Add($"{setting.Title}{only}: {text}");
            }
        return string.Join("; ", parts);
    }
}
