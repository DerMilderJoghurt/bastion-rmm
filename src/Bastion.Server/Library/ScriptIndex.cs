using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Library;

/// <summary>Skript, wie es Jobs, Checks und Geräte sehen.</summary>
/// <param name="Definition">Freigegebene Fassung, null = gesperrt.</param>
public sealed record IndexedScript(Guid Id, string Name, string Description, string Category, bool ForJobs, bool ForChecks, string State, string Origin, int Number, ScriptDefinition? Definition)
{
    /// <summary>Bausteine von Bastion gehen in beidem.</summary>
    public bool ForWorkflows { get; init; } = ForJobs;
    /// <summary>Gesetzt bei einem Baustein von Bastion. Der steht nicht in der Bibliothek.</summary>
    public Blocks.DeviceBlock? Block { get; init; }
}

/// <summary>Woher ein Wert kommt.</summary>
/// <param name="Mode">fixed (hier eingetragen) oder field (eigenes Feld). Alles andere heißt: wie im Skript festgelegt.</param>
/// <param name="Value">Wert oder technischer Name des Felds, Kennwörter verschlüsselt.</param>
public sealed record ScriptValue(string Mode, [property: AsIs] string Value = "")
{
    public const string Fixed = "fixed", Field = "field", Auto = "auto";
}

/// <summary>Verschlüsselt Kennwörter für Skripte. Jede Fassung gilt nur für ein Skript und eine Eingabe.</summary>
public sealed class ScriptVault(IDataProtectionProvider protection)
{
    public const string Mark = "enc:";
    private IDataProtector For(Guid script, string input) => protection.CreateProtector("Bastion.Scripts.Values.v1", script.ToString("N"), input.ToLowerInvariant());
    public static bool Sealed(string value) => value.StartsWith(Mark, StringComparison.Ordinal);
    public string Seal(Guid script, string input, string plain) => plain.Length == 0 ? "" : Mark + For(script, input).Protect(plain);
    /// <summary>null = nicht mehr lesbar.</summary>
    public string? Open(Guid script, string input, string value)
    {
        if (!Sealed(value)) return value;
        try { return For(script, input).Unprotect(value[Mark.Length..]); }
        catch (CryptographicException) { return null; }
    }
}

/// <summary>Alle Skripte im Speicher, damit Checks und Jobs ohne Umweg nachsehen können.</summary>
public sealed class ScriptIndex(ScriptVault vault)
{
    private volatile IReadOnlyDictionary<Guid, IndexedScript> _all = new Dictionary<Guid, IndexedScript>();
    public IEnumerable<IndexedScript> All => _all.Values;
    public IndexedScript? Find(Guid? id) => id is { } x ? _all.GetValueOrDefault(x) ?? Blocks.BlockCatalog.Find(x)?.Script : null;
    public IndexedScript? Find(string? id) => Guid.TryParse(id, out var x) ? Find(x) : null;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var rows = await db.Scripts.AsNoTracking().Select(s => new { s.Id, s.Name, s.Description, Category = s.Category == null ? "" : s.Category.Name, s.ForJobs, s.ForChecks, s.ForWorkflows, s.CurrentId, s.ReleasedId, s.Origin,
            Number = s.Release == null ? 0 : s.Release.Number, Json = s.Release == null ? null : s.Release.DefinitionJson }).ToListAsync(ct);
        _all = rows.ToDictionary(r => r.Id, r => new IndexedScript(r.Id, r.Name, r.Description, r.Category, r.ForJobs, r.ForChecks, r.ReleasedId is null ? ScriptEntity.Unchecked : r.ReleasedId == r.CurrentId ? ScriptEntity.Released : ScriptEntity.Newer,
            r.Origin, r.Number, r.Json is null ? null : ScriptDefinition.Parse(r.Json)) { ForWorkflows = r.ForWorkflows });
    }

    /// <summary>Warum sich das Skript nicht für diesen Zweck nehmen lässt, null = es geht.</summary>
    public static string? Unusable(IndexedScript? script, bool check) => script is null ? "Das Skript gibt es nicht mehr." : script.Definition is null ? $"„{script.Name}“ ist noch nicht geprüft und freigegeben."
        : check ? script.ForChecks ? null : $"„{script.Name}“ ist nicht für Checks gedacht. Schalte im Skript den Einsatz „Monitoring“ ein." : script.ForJobs ? null : $"„{script.Name}“ ist nicht für Jobs gedacht. Schalte im Skript den Einsatz „Job“ ein.";

    /// <summary>Warum es nicht zur Selbstheilung taugt, null = es geht. Dafür reicht „Monitoring“ oder „Job“.</summary>
    public static string? UnusableForHealing(IndexedScript? script)
        => script is { Definition: not null } ? script.ForChecks || script.ForJobs ? null : $"„{script.Name}“ ist nicht zur Selbstheilung gedacht. Schalte im Skript den Einsatz „Monitoring“ oder „Job“ ein." : Unusable(script, check: false);

    /// <summary>Warum es in einem Workflow nicht geht, null = es geht.</summary>
    public static string? UnusableInWorkflow(IndexedScript? script)
        => script is { Definition: not null } ? script.ForWorkflows ? null : $"„{script.Name}“ ist nicht für Workflows gedacht. Schalte im Skript den Einsatz „Workflow“ ein." : Unusable(script, check: false);

    // ---- Checks ----
    public const string NeedsRun = "Einen Check mit einem Skript darfst du nur mit dem Recht „Skripte am Gerät ausführen“ anlegen oder ändern.";
    /// <summary>Ob die Angaben ein anderes Skript oder andere Werte auf Geräten laufen lassen als bisher. Dafür braucht es das Recht zum Ausführen.</summary>
    public static bool Changes(string? sensor, IReadOnlyDictionary<string, string>? wanted, CheckEntity? before)
    {
        if ((before?.Sensor ?? sensor) != ScriptChecks.SensorId) return false;
        static string? Script(IReadOnlyDictionary<string, string>? s) => s?.GetValueOrDefault(ScriptChecks.ScriptField);
        static string Values(IReadOnlyDictionary<string, string>? s) => Write(Parse(s?.GetValueOrDefault(ScriptChecks.ValuesField)));
        return before is null || !string.Equals(Script(wanted), Script(before.Settings), StringComparison.OrdinalIgnoreCase) || Values(wanted) != Values(before.Settings);
    }

    /// <summary>Verschlüsselt die Werte im Check „Skript“. Er speichert sie als ein Feld.</summary>
    public (Dictionary<string, string> Hidden, string? Problem) SealCheck(IReadOnlyDictionary<string, string> settings)
    {
        var script = Find(settings.GetValueOrDefault(ScriptChecks.ScriptField));
        if (Unusable(script, check: true) is { } unusable) return ([], script is null && string.IsNullOrEmpty(settings.GetValueOrDefault(ScriptChecks.ScriptField)) ? "Bitte ein Skript wählen." : unusable);
        var (values, problem) = Clean(script!, Parse(settings.GetValueOrDefault(ScriptChecks.ValuesField)));
        return problem is not null ? ([], problem) : values.Count == 0 ? ([], null) : (new() { [ScriptChecks.ValuesField] = Write(values) }, null);
    }

    // ---- Werte ----
    public static Dictionary<string, ScriptValue> Parse(string? json)
    {
        try { return string.IsNullOrWhiteSpace(json) ? [] : new((JsonSerializer.Deserialize<Dictionary<string, ScriptValue>>(json, JsonSerializerOptions.Web) ?? []).Where(v => v.Value is not null), StringComparer.OrdinalIgnoreCase); }
        catch (JsonException) { return []; }
    }
    public static string Write(IReadOnlyDictionary<string, ScriptValue> values) => JsonSerializer.Serialize(values.OrderBy(v => v.Key, StringComparer.Ordinal).ToDictionary(v => v.Key, v => v.Value), JsonSerializerOptions.Web);

    /// <summary>Prüft die Werte für ein Skript und verschlüsselt Kennwörter. Eingaben, die es nicht mehr gibt, fallen weg.</summary>
    /// <param name="before">Bisherige Werte. Von dort kommt ein Kennwort, das nur als *** zurückkam.</param>
    public (Dictionary<string, ScriptValue> Values, string? Problem) Clean(IndexedScript script, IReadOnlyDictionary<string, ScriptValue>? given, IReadOnlyDictionary<string, ScriptValue>? before = null)
    {
        Dictionary<string, ScriptValue> result = new(StringComparer.OrdinalIgnoreCase);
        foreach (var input in script.Definition?.Inputs ?? [])
        {
            var value = given?.FirstOrDefault(g => g.Key.Equals(input.Name, StringComparison.OrdinalIgnoreCase)).Value;
            switch (value?.Mode)
            {
                case ScriptValue.Field when (value.Value ?? "").Trim() is { Length: > 0 and <= 64 } field: result[input.Name] = new(ScriptValue.Field, field); break;
                case ScriptValue.Field: return (result, $"Wähle für „{input.Label}“ ein eigenes Feld.");
                case ScriptValue.Fixed:
                    var text = value.Value ?? "";
                    if (input.Type == ScriptTypes.Password && text == ScriptMask.Stars) text = before?.FirstOrDefault(g => g.Key.Equals(input.Name, StringComparison.OrdinalIgnoreCase)).Value is { Mode: ScriptValue.Fixed } known ? known.Value : text;
                    if (input.Type == ScriptTypes.Password && ScriptVault.Sealed(text))
                    {
                        if (vault.Open(script.Id, input.Name, text) is null) return (result, $"Bitte „{input.Label}“ neu eingeben, das gespeicherte ist nicht mehr lesbar.");
                    }
                    else
                    {
                        (text, var problem) = ScriptTypes.Clean(input.Type, input.Label, text, input.Options);
                        if (problem is not null) return (result, problem);
                        if (input.Type == ScriptTypes.Password) text = vault.Seal(script.Id, input.Name, text);
                    }
                    if (text.Length == 0 && input.Required) return (result, $"Bitte „{input.Label}“ ausfüllen.");
                    result[input.Name] = new(ScriptValue.Fixed, text);
                    break;
                default:
                    if (input is { Required: true, Default: "", Field: "" }) return (result, $"Bitte „{input.Label}“ ausfüllen.");
                    break;
            }
        }
        return (result, script.Block is { } block ? Blocks.BlockCatalog.Problem(block, result) : null);
    }

    /// <summary>Für API und Protokoll: Kennwörter als ***.</summary>
    public static Dictionary<string, ScriptValue> Mask(ScriptDefinition? definition, IReadOnlyDictionary<string, ScriptValue> values)
        => values.ToDictionary(v => v.Key, v => v.Value.Mode == ScriptValue.Fixed && v.Value.Value.Length > 0 && (ScriptVault.Sealed(v.Value.Value) || definition?.Inputs.FirstOrDefault(i => i.Name.Equals(v.Key, StringComparison.OrdinalIgnoreCase))?.Type == ScriptTypes.Password) ? v.Value with { Value = Bastion.Shared.Contracts.ScriptMask.Stars } : v.Value);
}
