using System.Text.Json;
using Bastion.Sensors;
using Bastion.Server.Checks;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Sensors;

/// <summary>Womit ein neuer Check eines Sensors beginnt (ab 0.76.1).</summary>
/// <param name="Settings">Ohne das Feld, das jeder Check für sich ausfüllt, zum Beispiel die Adresse.</param>
/// <param name="Limits">Nur eingeschaltete Grenzwerte.</param>
/// <param name="Known">Grenzwerte, die es beim Speichern gab. Bringt ein neuerer Sensor weitere mit, gilt für die seine Vorgabe.</param>
public sealed record SensorStart(int IntervalSeconds, int[]? DailyAt, bool CatchUp, bool Live, Dictionary<string, string> Settings, Dictionary<string, double> Limits, int Confirm, bool Silent, string[]? Known = null, DateTimeOffset? UpdatedUtc = null, string? UpdatedBy = null)
{
    /// <summary>So steht es im Sensor.</summary>
    public static SensorStart Of(SensorManifest m) => new(m.IntervalSeconds, null, true, false, m.Fields.Where(f => f.Key != m.Subject && f.Default is not null).ToDictionary(f => f.Key, f => f.Default!), SensorRules.UsualLimits(m), m.Confirm, false);

    /// <summary>Eigene Standardwerte an die Fassung des Sensors angepasst, die gerade gilt: Was sie nicht mehr kennt oder nicht mehr zulässt, kommt aus ihrer Vorgabe.</summary>
    internal SensorStart For(SensorManifest m)
    {
        var usual = Of(m);
        var settings = usual.Settings;
        foreach (var field in m.Fields.Where(f => f.Key != m.Subject && Settings.ContainsKey(f.Key)))
            if (SensorRules.Settings(m with { Fields = [field with { Required = false }] }, Settings) is { Problem: null } good) settings[field.Key] = good.Settings.GetValueOrDefault(field.Key) ?? "";
        var limits = new Dictionary<string, double>();
        foreach (var limit in m.Limits)
            if (Limits.TryGetValue(limit.Key, out var value) && SensorRules.Limits(m, new Dictionary<string, double> { [limit.Key] = value }).Problem is null) limits[limit.Key] = value;
            else if ((Known?.Contains(limit.Key) != true || Limits.ContainsKey(limit.Key)) && limit.Default is { } preset) limits[limit.Key] = preset;
        return this with { Settings = settings, Limits = limits };
    }

    /// <summary>Schreibt alles in einen neuen Check.</summary>
    public void Apply(CheckEntity check)
        => (check.IntervalSeconds, check.DailyAt, check.CatchUp, check.Live, check.Settings, check.Limits, check.Confirm, check.Silent) = (IntervalSeconds, DailyAt, CatchUp, Live, new(Settings), new(Limits), Confirm, Silent);

    public CheckEntity ToCheck(SensorManifest m)
    {
        var check = new CheckEntity { Sensor = m.Id, Name = m.Name };
        Apply(check);
        return check;
    }
}

/// <summary>Eigene Standardwerte je Sensor. Vorhandene Checks ändern sich dadurch nicht, und ein neuerer Sensor überschreibt sie nicht.</summary>
public sealed class SensorStarts(TimeProvider time)
{
    private const string Key = "sensors.starts";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile IReadOnlyDictionary<string, SensorStart> _own = new Dictionary<string, SensorStart>();

    public SensorStart? Own(string sensor) => _own.GetValueOrDefault(sensor);
    public SensorStart For(SensorManifest m) => Own(m.Id)?.For(m) ?? SensorStart.Of(m);

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        if (await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct) is { Length: > 0 } saved)
            _own = JsonSerializer.Deserialize<Dictionary<string, SensorStart>>(saved) ?? [];
    }

    /// <returns>Problem in Worten oder null.</returns>
    public async Task<string?> SaveAsync(BastionDbContext db, SensorManifest m, CheckService.Input input, string by, CancellationToken ct)
    {
        var check = new CheckEntity();
        // Was jeder Check für sich braucht, darf hier leer sein.
        var open = m with { Fields = [.. m.Fields.Where(f => f.Key != m.Subject && !f.Secret).Select(f => f with { Required = false })] };
        if (CheckService.Fill(open, check, input with { Name = m.Name }) is { } problem) return problem;
        await StoreAsync(db, m.Id, new(check.IntervalSeconds, check.DailyAt, check.CatchUp, check.Live, check.Settings, check.Limits, check.Confirm, check.Silent, [.. m.Limits.Select(l => l.Key)], time.GetUtcNow(), by), ct);
        return null;
    }

    public Task ResetAsync(BastionDbContext db, string sensor, CancellationToken ct) => StoreAsync(db, sensor, null, ct);

    private async Task StoreAsync(BastionDbContext db, string sensor, SensorStart? start, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var own = new Dictionary<string, SensorStart>(_own);
            if (start is null) own.Remove(sensor); else own[sensor] = start;
            var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
            if (row is null) db.Settings.Add(row = new() { Key = Key });
            row.Value = JsonSerializer.Serialize(own);
            await db.SaveChangesAsync(ct);
            _own = own;
        }
        finally { _gate.Release(); }
    }
}
