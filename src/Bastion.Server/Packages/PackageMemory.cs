using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Packages;

/// <summary>
/// Merkt sich sechs Stunden lang, was ein Gerät bei einer Suche nach Paketen gefunden hat, auch „nichts gefunden“ (ab 0.113.0).
/// Manche Quellen erlauben nur wenige Abfragen, und ein anderes Gerät mit denselben Paketquellen fände dasselbe. Fehler merkt sich Bastion nicht, und alles liegt nur im Arbeitsspeicher.
/// </summary>
public sealed class PackageMemory(PackageRepositories repositories, TimeProvider time)
{
    public static readonly TimeSpan Keep = TimeSpan.FromHours(6);
    private const int Most = 1000;
    /// <summary>Hier finden alle Geräte dasselbe. Bei APT, DNF und den übrigen hängt es vom System des Geräts ab.</summary>
    private static readonly HashSet<string> Everywhere = ["winget", "cask", "brew"];

    private readonly ConcurrentDictionary<string, (DateTimeOffset At, IReadOnlyList<AppVersionDto> Hits)> _known = new();

    /// <summary>Verwalter, Suchwort in Kleinbuchstaben und die Paketquellen, die für das Gerät gelten.</summary>
    /// <param name="extension">Der Verwalter kommt aus einer Erweiterung, seine Paketquellen gibt also Bastion vor.</param>
    public async Task<string> KeyAsync(BastionDbContext db, Guid device, string manager, string q, bool extension, CancellationToken ct)
    {
        // Die Zugangsdaten einer Quelle können das Ergebnis ändern, stehen hier aber nur als Prüfsumme.
        var from = Everywhere.Contains(manager) ? "" : !extension ? device.ToString("N")
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(await repositories.ForAsync(db, device, ct)))));
        return $"{repositories.Version}|{manager}|{from}|{q.Trim().ToLowerInvariant()}";
    }

    public IReadOnlyList<AppVersionDto>? Find(string key) => _known.TryGetValue(key, out var known) && time.GetUtcNow() - known.At < Keep ? known.Hits : null;

    public void Remember(string key, IReadOnlyList<AppVersionDto> hits)
    {
        var now = time.GetUtcNow();
        if (_known.Count >= Most)
        {
            foreach (var (old, _) in _known.Where(k => now - k.Value.At >= Keep)) _known.TryRemove(old, out _);
            if (_known.Count >= Most) _known.Clear();
        }
        _known[key] = (now, hits);
    }

    /// <summary>Ob etwas installiert ist, weiß nur das Gerät selbst. Die Treffer stammen vielleicht von einem anderen.</summary>
    public static IReadOnlyList<AppVersionDto> For(IReadOnlyList<AppVersionDto> hits, string manager, UpdateStateDto? state)
    {
        var here = (state?.Apps ?? []).Where(a => a.Source == manager).Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Bei Installiertem nennt manche Quelle statt der neuesten die installierte Version, die gilt dann nur für jenes Gerät.
        return [.. hits.Select(h => here.Contains(h.Id) ? h with { Installed = true } : h.Installed == true ? h with { Installed = null, Version = "" } : h)];
    }
}
