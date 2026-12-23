using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Background;

/// <summary>
/// Werkzeuge von Sysinternals und NirSoft für den Hintergrundmodus. Bastion gibt keines davon weiter: Hier stehen nur Name, Adresse und
/// Prüfsumme, geladen wird direkt vom Hersteller auf das Gerät. Programme, die Kennwörter oder andere Zugangsdaten auslesen, gehören nicht hinein.
/// </summary>
public sealed class ToolCatalog(IHttpClientFactory http, TimeProvider time, ILogger<ToolCatalog> logger)
{
    public const string HttpClientName = "background-tools", Sysinternals = "sysinternals", NirSoft = "nirsoft";
    private const string ManifestUrl = "https://raw.githubusercontent.com/ScoopInstaller/Nirsoft/master/bucket/";
    private static readonly TimeSpan Fresh = TimeSpan.FromHours(12), Retry = TimeSpan.FromMinutes(10);

    /// <param name="Exe32">Programm für 32-Bit-Windows im selben Paket.</param>
    /// <param name="Url32">Eigenes Paket für 32-Bit-Windows.</param>
    public sealed record Tool(string Id, string Vendor, string Name, string Group, string Text, string Exe, string Url, string Sha,
        [property: JsonPropertyName("exe32")] string? Exe32 = null, string? ExeArm = null,
        [property: JsonPropertyName("url32")] string? Url32 = null, [property: JsonPropertyName("sha32")] string? Sha32 = null, bool Console = false);

    public static readonly IReadOnlyList<Tool> All = Load();
    private static readonly FrozenDictionary<string, Tool> ById = All.ToFrozenDictionary(t => t.Id, StringComparer.Ordinal);

    /// <summary>Prüfsummen neuerer Fassungen je Werkzeug, mit dem Zeitpunkt der Abfrage.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTimeOffset Until, string[] Hashes)> _current = new(StringComparer.Ordinal);

    private static IReadOnlyList<Tool> Load()
    {
        using var stream = typeof(ToolCatalog).Assembly.GetManifestResourceStream("background-tools") ?? throw new InvalidOperationException("Das Werkzeugverzeichnis fehlt.");
        return JsonSerializer.Deserialize<List<Tool>>(stream, JsonSerializerOptions.Web)!;
    }

    public static Tool? Find(string? id) => id is null ? null : ById.GetValueOrDefault(id);

    public static IEnumerable<IGrouping<string, Tool>> Groups(string vendor)
        => All.Where(t => t.Vendor == vendor).OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).GroupBy(t => t.Group).OrderBy(g => g.Key, StringComparer.CurrentCulture);

    public static void Configure(HttpClient client)
    {
        client.Timeout = TimeSpan.FromSeconds(6);
        client.MaxResponseContentBufferSize = 256 * 1024;
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Bastion-Server");
    }

    /// <summary>Auftrag an den Agent für ein Werkzeug, passend zur Architektur des Geräts.</summary>
    public async Task<BackgroundLaunch> LaunchAsync(Tool tool, string architecture, string? arguments, CancellationToken ct)
    {
        var microsoft = tool.Vendor == Sysinternals;
        var small = architecture == "x86";
        var exe = small ? tool.Exe32 ?? tool.Exe : architecture == "arm64" ? tool.ExeArm ?? tool.Exe : tool.Exe;
        var hashes = new List<string> { tool.Sha };
        if (tool.Sha32 is { } sha32) hashes.Add(sha32);
        if (!microsoft) hashes.AddRange(await CurrentAsync(tool.Id, ct));
        return new BackgroundLaunch("tool", tool.Name, exe, arguments, tool.Console, tool.Id, small ? tool.Url32 ?? tool.Url : tool.Url,
            hashes.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), microsoft, microsoft ? null : BackgroundProtocol.NirSoftReferer);
    }

    /// <summary>
    /// NirSoft signiert seine Programme nicht. Erscheint eine neue Version, steht ihre Prüfsumme im öffentlichen Verzeichnis des Paketverwalters
    /// Scoop. Geladen wird trotzdem nur von nirsoft.net. Ohne Antwort gilt die mitgelieferte Prüfsumme.
    /// </summary>
    private async Task<string[]> CurrentAsync(string id, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (_current.TryGetValue(id, out var known) && known.Until > now) return known.Hashes;
        try
        {
            using var client = http.CreateClient(HttpClientName);
            var hashes = HashesIn(await client.GetStringAsync(ManifestUrl + id + ".json", ct));
            _current[id] = (now + Fresh, hashes);
            return hashes;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogInformation("Prüfsumme für {Tool} nicht abgerufen: {Message}", id, ex.Message);
            _current[id] = (now + Retry, known.Hashes ?? []);
            return known.Hashes ?? [];
        }
    }

    /// <summary>Alle SHA-256 aus den Feldern „hash“ eines Verzeichniseintrags.</summary>
    internal static string[] HashesIn(string json)
    {
        var found = new List<string>();
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        Walk(document.RootElement, false);
        return [.. found.Distinct()];

        void Walk(JsonElement element, bool hash)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object: foreach (var p in element.EnumerateObject()) if (p.Name is not "autoupdate") Walk(p.Value, p.Name == "hash"); break;
                case JsonValueKind.Array: foreach (var item in element.EnumerateArray()) Walk(item, hash); break;
                case JsonValueKind.String when hash && element.GetString() is { Length: 64 } text && text.All(char.IsAsciiHexDigit): found.Add(text.ToLowerInvariant()); break;
            }
        }
    }
}
