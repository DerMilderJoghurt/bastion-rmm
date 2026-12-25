using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>
/// Bei welchen Gründen „Neustart ausstehend“ erscheint (ab 0.68.8). Der Server wertet aus, was die Geräte melden, deshalb gilt eine Änderung
/// sofort und auch für ältere Agents. Ausgeblendete Gründe bleiben am Gerät als Hinweis stehen.
/// </summary>
public sealed class RebootRules
{
    private const string Key = "reboot.ignored";
    public sealed record Reason(string Name, string Label, string Hint);

    /// <summary>Name = so meldet ihn der Agent (DeviceHealth.RebootReasons).</summary>
    public static readonly IReadOnlyList<Reason> All =
    [
        new("Windows-Update", "Windows-Update", "Ein installiertes Windows-Update wird erst nach dem Neustart wirksam."),
        new("Windows-Komponenten", "Windows-Komponenten", "Windows hat eigene Bestandteile geändert, etwa eine Rolle, ein Feature oder ein kumulatives Update."),
        new("Dateiersetzungen", "Dateien beim Neustart ersetzen", "Ein Programm möchte gesperrte Dateien beim nächsten Start austauschen. Das melden auch Drucker, Browser und Virenscanner, oft ohne dass es eilt."),
        new("Umbenennung", "Neuer Computername", "Der Computer wurde umbenannt und läuft noch unter dem alten Namen."),
        new("Systemupdate", "Linux: Systemupdate", "Linux verlangt nach einem Update einen Neustart, etwa für einen neuen Kernel (/var/run/reboot-required)."),
    ];

    private volatile IReadOnlySet<string> _ignored = new HashSet<string>();
    public IReadOnlySet<string> Ignored => _ignored;

    /// <summary>Gründe, die zählen. Was Bastion nicht kennt, zählt immer.</summary>
    public IReadOnlyList<string> Counting(AgentHealthDto? health) => health?.RebootReasons?.Where(r => !_ignored.Contains(r)).ToList() ?? [];
    public IReadOnlyList<string> Hidden(AgentHealthDto? health) => health?.RebootReasons?.Where(_ignored.Contains).ToList() ?? [];

    /// <summary>Null, wenn das Gerät nichts dazu meldet. Ohne genannten Grund zählt die Meldung selbst.</summary>
    public bool? Pending(AgentHealthDto? health)
        => health?.RebootPending is not true ? health?.RebootPending : health.RebootReasons is not { Count: > 0 } || Counting(health).Count > 0;

    /// <summary>Alle Gründe untereinander, für den Hinweis beim Darüberfahren (ab 0.78.0). Ausgeblendete stehen darunter, null = es gibt nichts zu sagen.</summary>
    public string? Tip(AgentHealthDto? health)
    {
        var (counting, hidden) = (Counting(health), Hidden(health));
        var lines = new List<string>();
        if (counting.Count > 0) lines.AddRange(counting.Select(LabelOf).Prepend(counting.Count == 1 ? "Grund für den Neustart" : $"{counting.Count} Gründe für den Neustart"));
        else if (Pending(health) == true) lines.Add("Das Gerät nennt keinen Grund.");
        if (hidden.Count > 0) lines.AddRange(hidden.Select(LabelOf).Prepend("Gemeldet, zählt aber nicht"));
        return lines.Count == 0 ? null : string.Join('\n', lines);
    }

    public static string LabelOf(string name) => All.FirstOrDefault(r => r.Name == name)?.Label ?? name;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var json = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        try { Set(json is null ? [] : JsonSerializer.Deserialize<string[]>(json) ?? []); }
        catch (JsonException) { Set([]); }
    }

    public async Task SaveAsync(BastionDbContext db, IEnumerable<string> ignored, CancellationToken ct)
    {
        Set(ignored);
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = JsonSerializer.Serialize(All.Select(r => r.Name).Where(_ignored.Contains));
        await db.SaveChangesAsync(ct);
    }

    internal void Set(IEnumerable<string> ignored) => _ignored = All.Select(r => r.Name).Intersect(ignored).ToHashSet();
}
