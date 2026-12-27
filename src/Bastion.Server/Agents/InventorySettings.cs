using System.Globalization;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>Stand des Inventars bei einem Gerät, das online ist.</summary>
public enum InventoryState { Ready, Soon, Overdue }

/// <summary>
/// Wie oft die Agents ihr Inventar von selbst melden (ab 0.68.8). Agents vor 0.72.0 kennen die Einstellung nicht und bleiben bei einer Stunde.
/// Beim Verbinden, nach einem Update-Suchlauf und auf Knopfdruck kommt das Inventar weiterhin sofort.
/// </summary>
public sealed class InventorySettings
{
    private const string Key = "inventory.minutes";
    public static readonly int Default = (int)AgentProtocol.InventoryInterval.TotalMinutes;
    public static readonly IReadOnlyList<int> Choices = [15, 30, 60, 120, 240, 480, 720, 1440];
    // Weniger oder mehr nimmt der Agent nicht an.
    public const int Min = 5, Max = 1440;

    private volatile int _minutes = Default;
    public int Minutes => _minutes;

    /// <summary>Der Abstand, an den sich ein Agent dieser Version hält.</summary>
    public TimeSpan For(string? agentVersion)
        => AgentFeatures.Supports(agentVersion, AgentFeatures.InventoryIntervalMinVersion) ? TimeSpan.FromMinutes(_minutes) : AgentProtocol.InventoryInterval;

    /// <summary>Länger als zwei Abstände kein Inventar.</summary>
    public bool Overdue(DateTimeOffset? last, string? agentVersion, DateTimeOffset now) => last is null || now - last > 2 * For(agentVersion) + TimeSpan.FromMinutes(5);

    /// <summary>
    /// Nach dem Einschalten schickt der Agent erst nur das Nötigste, das vollständige Inventar folgt bis zu fünf Minuten später. Überfällig ist es erst,
    /// wenn es auch danach fehlt.
    /// </summary>
    public static readonly TimeSpan AfterConnect = TimeSpan.FromMinutes(6);

    public InventoryState StateOf(DateTimeOffset? last, DateTimeOffset? connected, string? agentVersion, DateTimeOffset now)
        => !Overdue(last, agentVersion, now) ? InventoryState.Ready : connected is { } since && now - since < AfterConnect ? InventoryState.Soon : InventoryState.Overdue;

    /// <summary>„Alle 15 Minuten“, „Jede Stunde“, „Alle 4 Stunden“, „Einmal am Tag“.</summary>
    public static string Text(int minutes) => minutes switch { 60 => "Jede Stunde", 1440 => "Einmal am Tag", _ when minutes % 60 != 0 => $"Alle {minutes} Minuten", _ => $"Alle {minutes / 60} Stunden" };

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
        => Set(int.TryParse(await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct), out var minutes) ? minutes : Default);

    public async Task SaveAsync(BastionDbContext db, int minutes, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = minutes.ToString(CultureInfo.InvariantCulture);
        await db.SaveChangesAsync(ct);
        Set(minutes);
    }

    internal void Set(int minutes) => _minutes = minutes is >= Min and <= Max ? minutes : Default;
}
