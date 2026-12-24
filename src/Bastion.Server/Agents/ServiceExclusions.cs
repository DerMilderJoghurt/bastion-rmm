using System.Text.RegularExpressions;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>
/// Dienste, die der spätere Dienste-Check nicht prüfen soll (ab 0.70.2). Global, ein Eintrag je Zeile: Kurz- oder Anzeigename, „*“ und „%“ stehen für
/// beliebig viele Zeichen, alles andere gilt wörtlich.
/// </summary>
public sealed partial class ServiceExclusions
{
    public const string SettingKey = "services.excluded";
    public const int MaxEntries = 2000, MaxLength = 256;
    private volatile IReadOnlyList<string> _entries = [];
    public IReadOnlyList<string> Entries => _entries;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
        => _entries = Parse(await db.Settings.AsNoTracking().Where(s => s.Key == SettingKey).Select(s => s.Value).FirstOrDefaultAsync(ct));

    /// <returns>Wie viele Einträge dazukamen und wie viele wegfielen.</returns>
    public async Task<(int Added, int Removed)> SaveAsync(BastionDbContext db, string? text, CancellationToken ct)
    {
        var next = Parse(text);
        var change = (next.Except(_entries, StringComparer.OrdinalIgnoreCase).Count(), _entries.Except(next, StringComparer.OrdinalIgnoreCase).Count());
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == SettingKey, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = SettingKey });
        row.Value = string.Join('\n', next);
        await db.SaveChangesAsync(ct);
        _entries = next;
        return change;
    }

    public static IReadOnlyList<string> Parse(string? text)
        => (text ?? "").Replace("\0", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => l.Length > MaxLength ? l[..MaxLength] : l)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxEntries).ToList();

    /// <summary>Ein Eintrag nur aus Platzhaltern nimmt jeden Dienst aus.</summary>
    public static bool MatchesEverything(string entry) => entry.All(c => c is '*' or '%');

    public string? Match(string name, string? title) => Match(_entries, name, title);

    /// <summary>Der erste Eintrag, der auf den Dienst passt, null = keiner.</summary>
    public static string? Match(IEnumerable<string> entries, string name, string? title)
    {
        // Dienste je Anmeldung heißen unter Windows „Name_1a2b3“, jedes Mal mit anderer Endung.
        var tail = SessionTail().Match(name) is { Success: true } m ? m.Value : null;
        string? Short(string? text) => tail is not null && text?.EndsWith(tail, StringComparison.OrdinalIgnoreCase) == true ? text[..^tail.Length] : null;
        string?[] names = [name, title, Short(name), Short(title)];
        return entries.FirstOrDefault(e => names.Any(n => n is not null && Matches(e, n)));
    }

    [GeneratedRegex("(?<=.)_[0-9a-f]{4,8}$")]
    private static partial Regex SessionTail();

    /// <summary>Sucht die festen Teile der Reihe nach, ohne Zurückgehen. So bremst auch ein Eintrag mit vielen Platzhaltern nicht.</summary>
    internal static bool Matches(string entry, string text)
    {
        var parts = entry.Split('*', '%');
        if (parts.Length == 1) return string.Equals(entry, text, StringComparison.OrdinalIgnoreCase);
        if (!text.StartsWith(parts[0], StringComparison.OrdinalIgnoreCase)) return false;
        var at = parts[0].Length;
        foreach (var part in parts[1..^1])
        {
            var hit = text.IndexOf(part, at, StringComparison.OrdinalIgnoreCase);
            if (hit < 0) return false;
            at = hit + part.Length;
        }
        return text.Length - at >= parts[^1].Length && text.EndsWith(parts[^1], StringComparison.OrdinalIgnoreCase);
    }
}
