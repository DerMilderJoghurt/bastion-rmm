using Bastion.Server.Data;

namespace Bastion.Server.Agents;

/// <summary>
/// Betriebssystem in drei Teilen (ab 0.70.1): „Windows 11 Pro“, „26H2“, „26300.10251“. Bei Linux ist es die Distribution, ihre Version
/// und der Kernel, am Mac „macOS“, die Version und der Build. null = unbekannt.
/// </summary>
public sealed record OsParts(string? Name, string? Feature, string? Build)
{
    public static OsParts Of(AgentEntity a)
    {
        string? text = Text(a.OsDescription), display = Text(a.OsDisplayVersion), build = Text(a.OsBuild);
        switch (a.OsPlatform)
        {
            case "windows":
                if (text?.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase) == true) text = text["Microsoft ".Length..];
                // Der Agent hängt das Funktionsupdate an den Namen an.
                if (display is not null && text?.EndsWith(" " + display, StringComparison.OrdinalIgnoreCase) == true) text = text[..^(display.Length + 1)];
                return new(Text(text), display, build ?? (Text(a.OsVersion) is { } v && v.StartsWith("10.0.", StringComparison.Ordinal) ? v[5..] : Text(a.OsVersion)));
            case "linux" or "freebsd":
                var (name, version) = Split(text);
                version ??= build;
                if (version is not null && display is not null && !version.Contains(display, StringComparison.OrdinalIgnoreCase)) version += $" ({display})";
                return new(name, version ?? display, Kernel(a.OsVersion));
            default:
                return new(Split(text).Name, display ?? Text(a.OsVersion), build);
        }
    }

    /// <summary>Teilt „Debian GNU/Linux 13 (trixie)“ vor der ersten Zahl, die ein Wort beginnt.</summary>
    private static (string? Name, string? Version) Split(string? text)
    {
        if (text is null) return default;
        for (var i = 1; i < text.Length; i++)
            if (char.IsAsciiDigit(text[i]) && text[i - 1] == ' ') return (Text(text[..i]), Text(text[i..]));
        return (text, null);
    }

    /// <summary>„6.12.43.13“ aus „6.12.43+deb13“: Die vierte Zahl gehört nicht mehr zum Kernel.</summary>
    private static string? Kernel(string? version)
    {
        var numbers = (Text(version) ?? "").Split(' ')[^1].Split('.', '-', '+').TakeWhile(p => p.Length > 0 && p.All(char.IsAsciiDigit)).Take(3).ToList();
        return numbers.Count >= 2 ? string.Join('.', numbers) : null;
    }

    private static string? Text(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
