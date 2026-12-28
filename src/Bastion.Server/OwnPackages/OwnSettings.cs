using System.Text.Json;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.OwnPackages;

/// <summary>Grenzen für eigene Pakete.</summary>
/// <param name="MaxFile">Größte einzelne Datei in GB.</param>
/// <param name="LocalMax">So viele GB dürfen eigene Pakete im lokalen Speicher belegen, 0 = unbegrenzt.</param>
/// <param name="KeepFree">So viele GB bleiben auf dem Datenträger des Servers immer frei.</param>
/// <param name="KeepDays">Abgelöste Versionen frühestens so viele Tage nach dem Hochladen löschen, 0 = nie.</param>
/// <param name="Downloads">So viele Geräte laden gleichzeitig vom Server, 0 = unbegrenzt.</param>
/// <param name="Cache">Zwischenspeicher für entfernte Speicherorte in GB, 0 = aus, dann bleibt eine Datei nur, solange Geräte sie laden.</param>
/// <param name="KeepVersions">So viele der letzten freigegebenen Versionen bleiben, egal wie alt sie sind (ab 0.106.0).</param>
public sealed record OwnLimits(int MaxFile = 2, int LocalMax = 20, int KeepFree = 5, int KeepDays = 0, int Downloads = 3, int Cache = 10, int KeepVersions = 10)
{
    public const long Gb = 1L << 30;
    public string? Problem() => MaxFile is < 1 or > 50 ? "Die größte Datei muss zwischen 1 und 50 GB liegen."
        : LocalMax is < 0 or > 10_000 ? "Der Platz im lokalen Speicher muss zwischen 0 und 10.000 GB liegen."
        : KeepFree is < 1 or > 1000 ? "Der freie Platz muss zwischen 1 und 1.000 GB liegen."
        : KeepProblem(KeepDays, KeepVersions) is { } keep ? keep
        : Downloads is < 0 or > 50 ? "Gleichzeitig laden können zwischen 1 und 50 Geräte."
        : Cache is < 0 or > 1000 ? "Der Zwischenspeicher muss zwischen 1 und 1.000 GB liegen."
        : Cache > 0 && Cache < MaxFile ? "Der Zwischenspeicher muss mindestens so groß sein wie die größte Datei." : null;

    /// <summary>Gilt für die Einstellungen und für ein einzelnes Paket, null = wie in den Einstellungen.</summary>
    public static string? KeepProblem(int? days, int? versions) => days is < 0 or > 3650 ? "Alte Versionen lassen sich nach 1 bis 3.650 Tagen löschen."
        : versions is < 1 or > OwnPackageRules.MaxVersions ? $"Behalten lassen sich die letzten 1 bis {OwnPackageRules.MaxVersions} Versionen." : null;
    /// <summary>„nach 90 Tagen, die letzten 10 bleiben“</summary>
    public static string KeepText(int days, int versions) => days == 0 ? "nie" : $"{(days == 1 ? "nach 1 Tag" : $"nach {days} Tagen")}, {(versions == 1 ? "nur die letzte bleibt" : $"die letzten {versions} bleiben")}";
}

public sealed class OwnSettings
{
    private const string Key = "own-packages.limits";
    private volatile OwnLimits _limits = new();
    public OwnLimits Limits => _limits;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var json = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        try { _limits = json is null ? new() : JsonSerializer.Deserialize<OwnLimits>(json, JsonSerializerOptions.Web) is { } l && l.Problem() is null ? l : new(); }
        catch (JsonException) { _limits = new(); }
    }

    public async Task SaveAsync(BastionDbContext db, OwnLimits limits, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = JsonSerializer.Serialize(limits, JsonSerializerOptions.Web);
        await db.SaveChangesAsync(ct);
        _limits = limits;
    }
}
