using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Api;

/// <summary>Ein KI-Programm, wie es sich selbst beschreibt.</summary>
/// <param name="Id">Vergebene Kennung oder die Adresse, unter der seine Beschreibung liegt.</param>
/// <param name="Redirects">Adressen, zu denen es nach der Zustimmung zurück darf.</param>
public sealed record McpProgram(string Id, string Name, IReadOnlyList<string> Redirects);

/// <summary>
/// Welche KI-Programme sich über die Bastion-Anmeldung verbinden dürfen (ab 0.95.0). Entscheidend ist, wohin die Zustimmung zurückgeht: Den Namen kann sich jedes
/// Programm ausdenken, die Adresse nicht.
/// </summary>
public sealed partial class McpRules(IHttpClientFactory clients, IOptions<BastionOptions> options, DemoMode demo, TimeProvider time, ILogger<McpRules> logger)
{
    private const string Key = "mcp.signin";
    public const string HttpClientName = "mcp-programs";
    public const int MaxTargets = 50, MaxRedirects = 10, MaxAddress = 1000, NameLength = 60;

    /// <param name="On">Dürfen sich Programme über die Anmeldung verbinden? API-Keys gehen immer.</param>
    /// <param name="Targets">Weitere erlaubte Ziele, eines je Zeile.</param>
    public sealed record Values(bool On = true, string Targets = "");

    /// <summary>Ein Ziel ohne Pfad gilt für den ganzen Rechner, mit „*“ am Ende für alles, was so anfängt.</summary>
    public static readonly IReadOnlyList<(string Name, string[] Targets)> Known =
    [
        ("Claude", ["claude.ai/api/mcp/auth_callback", "claude.com/api/mcp/auth_callback"]),
        ("ChatGPT", ["chatgpt.com/connector_platform_oauth_redirect", "chatgpt.com/connector/oauth/*"]),
        // Unter derselben Adresse holen sich auch fremde Programme ihre Zustimmung ab, deshalb nur dieser Anfang.
        ("Gemini", ["oauth-redirect.googleusercontent.com/r/user_bound_custom-mcp-*", "oauth-redirect.googleusercontent.com/a/user_bound_custom-mcp-*"]),
    ];

    private volatile Values _current = new();
    public Values Current { get => _current; internal set => _current = value; }

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var json = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        try { _current = json is null ? new() : JsonSerializer.Deserialize<Values>(json) ?? new(); }
        catch (JsonException) { _current = new(On: false); }
    }

    public async Task SaveAsync(BastionDbContext db, Values values, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = JsonSerializer.Serialize(values);
        await db.SaveChangesAsync(ct);
        _current = values;
    }

    /// <summary>Adresse von Bastion, unter der die Anmeldung läuft; null = sie ist aus oder geht hier nicht, weil die Verbindung nicht verschlüsselt ist.</summary>
    /// <param name="connected">Für Programme, die schon verbunden sind: Sie behalten ihren Zugriff, auch wenn sich keine neuen mehr verbinden dürfen.</param>
    public string? ServerFor(HttpRequest request, bool connected = false)
        => (_current.On || connected) && !demo.Enabled && PublicServerUrl.Resolve(options, request).Url is var url && Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.IsLoopback) ? url : null;

    // ---- Ziele ----
    [GeneratedRegex(@"^(?<host>[a-z0-9](?:[a-z0-9-]*[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]*[a-z0-9])?)+(?::\d{1,5})?)(?<path>/[A-Za-z0-9._~!$&'()+,;=:@/-]*\*?)?$", RegexOptions.CultureInvariant)] private static partial Regex Target();

    /// <returns>Einheitliche Liste oder der Grund, warum sie nicht geht.</returns>
    public static (string? Text, string? Error) CheckTargets(string? list)
    {
        var parts = new List<string>();
        foreach (var given in (list ?? "").Split([' ', ',', ';', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            var text = given.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? given[8..] : given;
            var slash = text.IndexOf('/');
            text = slash < 0 ? text.ToLowerInvariant() : text[..slash].ToLowerInvariant() + (slash == text.Length - 1 ? "" : text[slash..]);
            if (text.Length > 300 || !Target().IsMatch(text)) return (null, $"„{given}“ ist keine Adresse wie ki.example.com oder ki.example.com/callback.");
            if (!parts.Contains(text)) parts.Add(text);
        }
        return parts.Count > MaxTargets ? (null, $"Es gehen höchstens {MaxTargets} Adressen.") : (string.Join('\n', parts), null);
    }

    private static string HostOf(string target) => target.Split('/', 2)[0];
    private IEnumerable<string> Own => _current.Targets.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private static bool Fits(string target, Uri uri)
    {
        var parts = target.Split('/', 2);
        if (!uri.Authority.Equals(parts[0], StringComparison.OrdinalIgnoreCase)) return false;
        if (parts.Length == 1) return true;
        var path = "/" + parts[1];
        return path.EndsWith('*') ? uri.AbsolutePath.StartsWith(path[..^1], StringComparison.Ordinal) : uri.AbsolutePath == path;
    }

    /// <summary>Eine Adresse, an der es nichts zu deuten gibt. Browser und .NET lesen Umwege wie „/../“ oder „\“ verschieden.</summary>
    private static Uri? Plain(string? address)
        => address is { Length: > 0 and <= MaxAddress } && address.All(c => c is > ' ' and < '\x7f' and not ('\\' or '"' or '<' or '>')) && !address.Contains('#') && Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0
           && !address.Split('?')[0].Split('/').Skip(3).Any(p => Uri.UnescapeDataString(p) is "." or "..") ? uri : null;

    /// <summary>Darf ein Programm diese Adresse überhaupt nennen? https oder der eigene PC.</summary>
    public static bool IsRedirect(string? address) => Plain(address) is { } uri && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && IsHere(uri));

    /// <summary>Führt die Adresse zu einem Programm auf dem PC, an dem der Benutzer sitzt?</summary>
    public static bool IsHere(Uri uri) => uri.Host is "localhost" or "127.0.0.1" or "[::1]";

    /// <summary>Gehört die gewünschte Adresse zu denen des Programms? Auf dem eigenen PC wechselt der Port bei jedem Start.</summary>
    public static bool Belongs(IEnumerable<string> registered, string wanted)
        => registered.Any(r => r == wanted || Plain(r) is { } a && Plain(wanted) is { } b && a.Scheme == Uri.UriSchemeHttp && b.Scheme == Uri.UriSchemeHttp && IsHere(a) && a.Host == b.Host && a.PathAndQuery == b.PathAndQuery);

    /// <summary>Darf die Zustimmung an diese Adresse gehen?</summary>
    public bool Allows(string address) => IsRedirect(address) && new Uri(address) is var uri && (IsHere(uri) || Known.SelectMany(k => k.Targets).Concat(Own).Any(t => Fits(t, uri)));

    /// <summary>Hersteller zu einer mitgelieferten Adresse; null = sie steht dort nicht.</summary>
    public static string? MakerOf(string address) => Plain(address) is { } uri ? Known.FirstOrDefault(k => k.Targets.Any(t => Fits(t, uri))).Name : null;

    // ---- Programme, die sich über eine Adresse ausweisen ----
    private readonly ConcurrentDictionary<string, (McpProgram? Program, DateTimeOffset Until)> _seen = new(StringComparer.Ordinal);

    public static bool IsAddress(string client) => client.StartsWith("https://", StringComparison.Ordinal);

    /// <summary>Nur von Rechnern, die erlaubt sind. Sonst könnte jeder Bastion beliebige Adressen abrufen lassen.</summary>
    internal bool MayAsk(string client) => client.Length <= 500 && Plain(client) is { AbsolutePath.Length: > 1 } uri && uri.Scheme == Uri.UriSchemeHttps && Known.SelectMany(k => k.Targets).Concat(Own).Any(t => HostOf(t).Equals(uri.Authority, StringComparison.OrdinalIgnoreCase));

    /// <summary>Holt die Beschreibung eines Programms (Client ID Metadata Document).</summary>
    public async Task<McpProgram?> AskAsync(string client, CancellationToken ct)
    {
        if (!MayAsk(client)) return null;
        var now = time.GetUtcNow();
        if (_seen.TryGetValue(client, out var known) && known.Until > now) return known.Program;
        McpProgram? program = null;
        try
        {
            using var http = clients.CreateClient(HttpClientName);
            using var answer = await http.GetAsync(client, ct);
            if (answer.IsSuccessStatusCode) program = Read(client, await answer.Content.ReadAsStringAsync(ct));
            if (program is null) logger.LogWarning("KI-Programm {Client}: Die Beschreibung ist unbrauchbar (HTTP {Status})", client, (int)answer.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested) { logger.LogWarning("KI-Programm {Client}: Die Beschreibung ist nicht erreichbar ({Error})", client, ex.Message); }
        if (_seen.Count > 200) _seen.Clear();
        _seen[client] = (program, now + (program is null ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(10)));
        return program;
    }

    internal static McpProgram? Read(string client, string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Word(root, "client_id") != client) return null;
            return Redirects(root) is { Count: > 0 } redirects ? new(client, NameOf(Word(root, "client_name"), new Uri(client).Host), redirects) : null;
        }
        catch (JsonException) { return null; }
    }

    internal static string? Word(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <returns>null = es fehlen welche, es sind zu viele oder eine geht nicht.</returns>
    internal static IReadOnlyList<string>? Redirects(JsonElement o)
    {
        if (!o.TryGetProperty("redirect_uris", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() is 0 or > MaxRedirects) return null;
        var all = list.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : null).ToList();
        return all.TrueForAll(IsRedirect) ? [.. all.OfType<string>().Distinct()] : null;
    }

    /// <summary>Der Name kommt von außen: ohne Umbrüche und unsichtbare Zeichen, die ihn anders aussehen ließen.</summary>
    internal static string NameOf(string? given, string fallback, int length = NameLength)
    {
        var name = Validation.Clean(Regex.Replace(given ?? "", @"[\p{C}\p{Z}]+", " "), length);
        return name.Length > 0 ? name : fallback;
    }

    public static void Configure(HttpClient http)
    {
        http.Timeout = TimeSpan.FromSeconds(5);
        http.MaxResponseContentBufferSize = 64 * 1024;
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Bastion-RMM");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }
}
