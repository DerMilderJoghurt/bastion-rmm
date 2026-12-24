using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices;

/// <summary>
/// Gerätekategorien speichern (ab 0.70.2). Alles steht als eine Liste in den Einstellungen, denn es sind wenige, und die Reihenfolge gehört dazu.
/// Die geltende Liste liegt in <see cref="NetworkDeviceKinds.All"/>.
/// </summary>
public sealed class DeviceCategories
{
    public const string SettingKey = "device.categories";
    public const int Max = 100, MaxName = 60;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
        => NetworkDeviceKinds.Use(Parse(await db.Settings.AsNoTracking().Where(s => s.Key == SettingKey).Select(s => s.Value).FirstOrDefaultAsync(ct)));

    /// <summary>Mitgelieferte fehlen nie. Neue aus einer späteren Version stehen vor „Sonstiges“.</summary>
    internal static IReadOnlyList<NetworkDeviceKinds.Kind> Parse(string? json)
    {
        List<NetworkDeviceKinds.Kind> list = [];
        try { if (json is not null) list = (JsonSerializer.Deserialize<List<NetworkDeviceKinds.Kind>>(json, JsonSerializerOptions.Web) ?? []).Where(Valid).DistinctBy(k => k.Key).Take(Max).ToList(); }
        catch (JsonException) { }
        if (list.Count == 0) return NetworkDeviceKinds.BuiltIn;
        foreach (var b in NetworkDeviceKinds.BuiltIn.Where(b => list.All(k => k.Key != b.Key)))
        {
            var at = list.FindIndex(k => k.Key == NetworkDeviceKinds.Other);
            list.Insert(at < 0 ? list.Count : at, b);
        }
        return list;
    }

    private static bool Valid(NetworkDeviceKinds.Kind? k) => k is { Key.Length: > 0 and <= 32, Label.Length: > 0 and <= MaxName }
        && NetworkDeviceKinds.Symbols.Any(s => s.Key == k.Symbol) && NetworkDeviceKinds.Colors.Any(c => c.Key == k.Color);

    /// <summary>Ändert die Liste. change bekommt eine Kopie und gibt zurück, warum es nicht geht (null = speichern).</summary>
    public async Task<string?> ChangeAsync(BastionDbContext db, Func<List<NetworkDeviceKinds.Kind>, string?> change, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var list = NetworkDeviceKinds.All.ToList();
            if (change(list) is { } error) return error;
            if (list.Count > Max) return $"Mehr als {Max} Kategorien gehen nicht.";
            if (!list.All(Valid)) return "Ungültige Kategorie.";
            var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == SettingKey, ct);
            if (row is null) db.Settings.Add(row = new SettingEntity { Key = SettingKey });
            row.Value = JsonSerializer.Serialize(list.Select(k => new { k.Key, k.Label, k.Symbol, k.Color, k.Active }), JsonSerializerOptions.Web);
            await db.SaveChangesAsync(ct);
            NetworkDeviceKinds.Use(list);
            return null;
        }
        finally { _gate.Release(); }
    }

    public static string NewKey() => "own-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));

    /// <summary>Zuweisungen, deren Filter diese Kategorie nennt.</summary>
    public static async Task<List<AssignmentRuleEntity>> RulesAsync(BastionDbContext db, string key, CancellationToken ct)
        => (await db.AssignmentRules.ToListAsync(ct)).Where(r => AssignmentBranches.Of(r).Nodes.Any(n => n.Field == "category" && n.Value == key)).ToList();

    internal static void Replace(FilterNode n, string from, string to)
    {
        if (n.Field == "category" && n.Value == from) n.Value = to;
        foreach (var i in n.Items ?? []) Replace(i, from, to);
    }
}
