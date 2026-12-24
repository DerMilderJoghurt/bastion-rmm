using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Users;

/// <summary>Wann Bastion jemanden von selbst abmeldet (ab 0.70.3): global als Vorgabe, je Benutzer nur strenger.</summary>
public sealed record SignOutRule
{
    public const int Default = 720, Min = 5, Max = 43200;
    public static readonly IReadOnlyList<int> Choices = [15, 30, 60, 120, 240, 480, Default, 1440, 0];

    /// <summary>Wenn in dem Browser kein Bastion mehr offen ist.</summary>
    public bool Close { get; init; }
    /// <summary>Wenn der PC gesperrt wird. Das merkt nur ein Browser mit Idle Detection.</summary>
    public bool Lock { get; init; }
    /// <summary>So viele Minuten ohne Eingabe; 0 = unbegrenzt.</summary>
    public int Minutes { get; init; } = Default;

    [JsonIgnore] public bool Unlimited => Minutes == 0;
    [JsonIgnore] public string TimeText => Text(Minutes);
    [JsonIgnore] public string Summary => string.Join(", ", new[] { Unlimited ? "ohne Eingabe unbegrenzt" : $"nach {TimeText} ohne Eingabe", Close ? "Browser geschlossen" : null, Lock ? "PC gesperrt" : null }.Where(t => t is not null));

    public static string Text(int minutes) => minutes switch
    {
        0 => "Unbegrenzt",
        _ when minutes % 1440 == 0 => minutes == 1440 ? "1 Tag" : $"{minutes / 1440} Tage",
        _ when minutes % 60 == 0 => minutes == 60 ? "1 Stunde" : $"{minutes / 60} Stunden",
        _ => $"{minutes} Minuten",
    };

    public static bool Valid(int minutes) => minutes is 0 or (>= Min and <= Max);

    /// <summary>Von beiden das Strengere. Ein Benutzer kann die Vorgabe also nicht lockern.</summary>
    public SignOutRule With(SignOutRule? own) => own is null ? this : new()
    {
        Close = Close || own.Close, Lock = Lock || own.Lock,
        Minutes = Minutes == 0 ? own.Minutes : own.Minutes == 0 ? Minutes : Math.Min(Minutes, own.Minutes),
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);
    public static SignOutRule? Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<SignOutRule>(json, JsonSerializerOptions.Web) is { } rule && Valid(rule.Minutes) ? rule : null; }
        catch (JsonException) { return null; }
    }
}

/// <summary>Die Vorgabe für alle, im Speicher.</summary>
public sealed class SignOutSettings
{
    private const string Key = "session.signout";
    private volatile SignOutRule _current = new();
    public SignOutRule Current => _current;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
        => _current = SignOutRule.Parse(await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct)) ?? new();

    public async Task SaveAsync(BastionDbContext db, SignOutRule rule, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = rule.ToJson();
        await db.SaveChangesAsync(ct);
        _current = rule;
    }
}

/// <summary>Für das gemeinsame Formular.</summary>
/// <param name="Given">Vorgabe, die sich hier nicht lockern lässt; null = das ist die Vorgabe selbst.</param>
public sealed record SignOutFields(SignOutRule Rule, SignOutRule? Given);
