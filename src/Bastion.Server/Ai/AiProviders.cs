using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Server.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Ai;

/// <summary>Wie ein Anbieter angesprochen wird. Fast alle können die Schnittstelle „Chat Completions“ von OpenAI, OpenAI selbst verlangt für Werkzeuge „Responses“.</summary>
public static class AiKinds
{
    public const string Claude = "claude", Responses = "responses", Chat = "chat";
}

/// <param name="Fixed">Die Adresse gehört zum Anbieter und lässt sich nicht ändern.</param>
/// <param name="Usage">Meldet den Verbrauch, wenn man ihn danach fragt. Andere lehnen die Frage ab.</param>
public sealed record AiTemplate(string Key, string Name, string Kind, string Address, bool Fixed, string Hint = "", bool Usage = false)
{
    public static readonly IReadOnlyList<AiTemplate> All =
    [
        new("claude", "Claude (Anthropic)", AiKinds.Claude, "https://api.anthropic.com", true, "Den Schlüssel gibt es in der Claude Console. Ein Abo bei claude.ai reicht dafür nicht."),
        new("openai", "OpenAI", AiKinds.Responses, "https://api.openai.com/v1", true, "Den Schlüssel gibt es auf platform.openai.com. Ein Abo bei ChatGPT reicht dafür nicht."),
        new("gemini", "Google Gemini", AiKinds.Chat, "https://generativelanguage.googleapis.com/v1beta/openai", true, "Den Schlüssel gibt es in Google AI Studio.", Usage: true),
        new("mistral", "Mistral", AiKinds.Chat, "https://api.mistral.ai/v1", true),
        new("openrouter", "OpenRouter", AiKinds.Chat, "https://openrouter.ai/api/v1", true, "Ein Schlüssel für die Modelle vieler Anbieter.", Usage: true),
        new("azure", "Azure OpenAI", AiKinds.Responses, "https://NAME.openai.azure.com/openai/v1", false, "Als Modell trägst du den Namen deiner Bereitstellung ein."),
        new("ollama", "Ollama", AiKinds.Chat, "http://SERVER:11434/v1", false, "Läuft in deinem Netz, es geht nichts nach draußen. Das Modell muss Werkzeuge können. Ollama gibt Modellen oft nur wenig Platz, stell ihn dort auf mindestens 32.000 Tokens.", Usage: true),
        new("lmstudio", "LM Studio", AiKinds.Chat, "http://SERVER:1234/v1", false, "Läuft in deinem Netz, es geht nichts nach draußen. Das Modell muss Werkzeuge können.", Usage: true),
        new("other", "Anderer Anbieter", AiKinds.Chat, "", false, "Geht mit allem, was die Schnittstelle von OpenAI kann, zum Beispiel vLLM, LocalAI, llama.cpp, LiteLLM oder Groq. Die Adresse endet meist auf /v1."),
    ];

    public static AiTemplate Of(string? key) => All.FirstOrDefault(t => t.Key == key) ?? All[^1];
}

/// <summary>Euro je eine Million Tokens.</summary>
/// <param name="Cached">Eingabe aus dem Zwischenspeicher des Anbieters. null = wie normale Eingabe.</param>
public sealed record AiPrice(decimal In, decimal Out, decimal? Cached = null);

/// <param name="Room">So viele Tokens passen ins Gespräch. Ältere Fragen fallen danach weg.</param>
public sealed record AiConfig(string Address = "", string Secret = "", int Room = 100_000)
{
    public IReadOnlyList<string> Models { get; init; } = [];
    /// <summary>Namen, IP- und E-Mail-Adressen gehen nur als Platzhalter an den Anbieter, siehe AiMask.</summary>
    public bool Hide { get; init; }
    /// <summary>Preise je Modell, so wie jemand sie eingetragen hat.</summary>
    public IReadOnlyDictionary<string, AiPrice> Prices { get; init; } = new Dictionary<string, AiPrice>();
    [JsonIgnore] public bool Local => IsLocal(Address);

    /// <summary>Im eigenen Netz: Es gehen keine Daten nach draußen, und http ist erlaubt.</summary>
    internal static bool IsLocal(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var u)) return false;
        if (u.IsLoopback) return true;
        if (IPAddress.TryParse(u.Host.Trim('[', ']'), out var ip))
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            var b = ip.GetAddressBytes();
            return ip.AddressFamily == AddressFamily.InterNetwork ? b[0] == 10 || b[0] == 172 && b[1] is >= 16 and < 32 || b[0] == 192 && b[1] == 168 || b[0] == 100 && b[1] is >= 64 and < 128 : ip.IsIPv6UniqueLocal || ip.IsIPv6LinkLocal;
        }
        return !u.Host.Contains('.') || new[] { ".local", ".lan", ".internal", ".home.arpa", ".fritz.box", ".localdomain" }.Any(e => u.Host.EndsWith(e, StringComparison.OrdinalIgnoreCase));
    }

    public string? Problem(AiTemplate template)
    {
        if (!Uri.TryCreate(Address, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.UserInfo.Length > 0 || u.Query.Length > 0 || Address.Contains("//SERVER", StringComparison.Ordinal) || Address.Contains("//NAME.", StringComparison.Ordinal))
            return "Bitte die Adresse prüfen, zum Beispiel http://192.168.1.20:11434/v1.";
        if (u.Scheme == "http" && !Local) return "Ohne https geht es nur im eigenen Netz, sonst liest unterwegs jeder mit.";
        if (Secret.Length == 0 && !Local && template.Key != "other") return "Bitte den Schlüssel eintragen.";
        if (Models.Count == 0) return "Bitte mindestens ein Modell eintragen.";
        return Room is < 4_000 or > 2_000_000 ? "Der Platz liegt zwischen 4.000 und 2.000.000 Tokens." : null;
    }
}

/// <summary>Text für den Benutzer. Ein Schlüssel steht nie darin.</summary>
public sealed class AiException(string text, Exception? inner = null) : Exception(text, inner);

/// <summary>Die eingerichteten KI-Anbieter und ob es den KI-Chat gibt (ab 0.113.0). Ab Werk ist er aus.</summary>
public sealed class AiStore(IDataProtectionProvider protection)
{
    private const string Key = "ai.chat";

    /// <param name="Daily">Fragen je Benutzer und Tag, 0 = ohne Grenze.</param>
    /// <param name="Days">So lange bleiben Unterhaltungen ohne neue Nachricht liegen, danach kommen sie in den Papierkorb.</param>
    /// <param name="Direct">„Änderungen ohne Rückfrage“: Die KI ändert sofort, mit den Rechten des Benutzers und ohne Plan. Ab Werk aus.</param>
    /// <param name="TrashDays">So lange bleibt etwas im Papierkorb.</param>
    /// <param name="MonthlyUser">Grenze je Benutzer und Monat in Euro, 0 = ohne.</param>
    /// <param name="MonthlyAll">Grenze für alle zusammen, 0 = ohne.</param>
    public sealed record Values(bool Enabled = false, int Daily = 200, int Days = 30, bool Direct = false, int TrashDays = 30, decimal MonthlyUser = 0, decimal MonthlyAll = 0, bool Web = false)
    {
        public Values Clean() => this with { Daily = Math.Clamp(Daily, 0, 100_000), Days = Math.Clamp(Days, 1, 3650), TrashDays = Math.Clamp(TrashDays, 1, 3650), MonthlyUser = Math.Clamp(MonthlyUser, 0, 1_000_000), MonthlyAll = Math.Clamp(MonthlyAll, 0, 1_000_000) };
    }

    private IDataProtector Protector => protection.CreateProtector("Bastion.Ai.v1");
    private volatile IReadOnlyList<AiProviderEntity> _all = [];
    private volatile Values _current = new();

    public Values Current { get => _current; internal set => _current = value; }
    public IReadOnlyList<AiProviderEntity> All { get => _all; internal set => _all = value; }
    public IEnumerable<AiProviderEntity> Active => _all.Where(p => p.Enabled);
    public AiProviderEntity? Find(Guid id) => _all.FirstOrDefault(p => p.Id == id);
    /// <summary>Der Chat ist an, und es gibt jemanden, der antwortet.</summary>
    public bool Ready => _current.Enabled && Active.Any();

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        _all = await db.AiProviders.AsNoTracking().OrderBy(p => p.Order).ThenBy(p => p.Name).ToListAsync(ct);
        try { if (await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct) is { } json) _current = (JsonSerializer.Deserialize<Values>(json, JsonSerializerOptions.Web) ?? new()).Clean(); }
        catch (JsonException) { }
    }

    public async Task SaveAsync(BastionDbContext db, Values values, CancellationToken ct)
    {
        values = values.Clean();
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = JsonSerializer.Serialize(values, JsonSerializerOptions.Web);
        await db.SaveChangesAsync(ct);
        _current = values;
    }

    public static AiConfig Read(AiProviderEntity p) { try { return JsonSerializer.Deserialize<AiConfig>(p.ConfigJson, JsonSerializerOptions.Web) ?? new(); } catch (JsonException) { return new(); } }
    public static string Write(AiConfig c) => JsonSerializer.Serialize(c, JsonSerializerOptions.Web);

    public string Seal(string secret) => secret.Length == 0 ? "" : Protector.Protect(secret);
    public string Open(AiConfig c)
    {
        try { return c.Secret.Length == 0 ? "" : Protector.Unprotect(c.Secret); }
        catch (CryptographicException ex) { throw new AiException("Der gespeicherte Schlüssel dieses Anbieters ist nicht mehr lesbar. Ein Administrator muss ihn neu eintragen.", ex); }
    }
}
