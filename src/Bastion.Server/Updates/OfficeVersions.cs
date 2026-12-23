using System.Collections.Frozen;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Updates;

/// <summary>
/// Kennt die neueste Version von Microsoft 365 und Office je Update-Kanal (ab 0.68.2). Microsoft veröffentlicht sie als JSON, der Server
/// fragt zweimal am Tag und schickt dabei nichts über die Geräte mit. Verglichen wird nur innerhalb des Kanals: Ein Gerät im
/// halbjährlichen Kanal ist nicht veraltet, nur weil der aktuelle Kanal weiter ist.
/// </summary>
public sealed partial class OfficeVersions(IHttpClientFactory http, ILogger<OfficeVersions> logger) : BackgroundService
{
    public const string HttpClientName = "office-versions", Url = "https://clients.config.office.net/releases/v1.0/OfficeReleases";
    private const string Id = "c2r", Source = "office";
    /// <summary>Kennung in der Liste der Updates.</summary>
    public const string UpdateId = Source + ":" + Id;
    private const int MaxBytes = 8 * 1024 * 1024;
    private static readonly TimeSpan Interval = TimeSpan.FromHours(12), Retry = TimeSpan.FromMinutes(30);

    /// <summary>Kanal (GUID aus der Update-Adresse) → neueste Version.</summary>
    private volatile FrozenDictionary<string, string> _latest = FrozenDictionary<string, string>.Empty;

    private static readonly Dictionary<string, string> Channels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["492350f6-3a01-4f97-b9c0-c7c6ddf67d60"] = "Aktueller Kanal", ["64256afe-f5d9-4f86-8936-8840a6a4f5be"] = "Aktueller Kanal (Vorschau)",
        ["55336b82-a18d-4dd6-b5f6-9e5095c314a6"] = "Monatlicher Enterprise-Kanal", ["7ffbc6bf-bc32-4f92-8982-f9dd17fd3114"] = "Halbjährlicher Enterprise-Kanal",
        ["b8f9b850-328d-4355-9145-c59439a0c4cf"] = "Halbjährlicher Enterprise-Kanal (Vorschau)", ["5440fd1f-7ecb-4221-8110-145efaa6372f"] = "Beta-Kanal",
        ["f2e724c1-748f-4b47-8fb8-8e0d210e9208"] = "Office LTSC 2019", ["5030841d-c919-4594-8d2d-84ae4f96e58e"] = "Office LTSC 2021", ["7983bac0-e531-40cf-be00-fd24fe66619c"] = "Office LTSC 2024",
    };

    public static void Configure(HttpClient client)
    {
        client.Timeout = TimeSpan.FromSeconds(60);
        client.MaxResponseContentBufferSize = MaxBytes;
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Bastion-Server");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var ok = await RefreshAsync(stoppingToken);
            try { await Task.Delay(ok ? Interval : Retry, stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }

    private async Task<bool> RefreshAsync(CancellationToken ct)
    {
        try
        {
            using var client = http.CreateClient(HttpClientName);
            var latest = Parse(await client.GetStringAsync(Url, ct));
            if (latest.Count == 0) throw new JsonException("keine Kanäle");
            _latest = latest.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            // Ohne Internet am Server gilt der letzte Stand weiter, Geräte gelten dann eben nicht als veraltet.
            logger.LogInformation("Neueste Office-Versionen nicht abgerufen: {Message}", ex.Message);
            return false;
        }
    }

    private sealed record Release(string? CdnBaseUrl);
    private sealed record Channel(string? LatestVersion, List<Release>? OfficeVersions);

    [GeneratedRegex(@"([0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})/?$", RegexOptions.IgnoreCase)] private static partial Regex Guid();

    /// <summary>Liste der Kanäle mit latestVersion; die GUID steht nur in cdnBaseUrl der einzelnen Ausgaben.</summary>
    internal static Dictionary<string, string> Parse(string json)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var channel in JsonSerializer.Deserialize<List<Channel>>(json, JsonSerializerOptions.Web) ?? [])
        {
            if (!Version.TryParse(channel.LatestVersion, out _)) continue;
            foreach (var release in channel.OfficeVersions ?? [])
                if (release.CdnBaseUrl is { } url && Guid().Match(url) is { Success: true } m) { result[m.Groups[1].Value] = channel.LatestVersion; break; }
        }
        return result;
    }

    internal void Set(IReadOnlyDictionary<string, string> latest) => _latest = latest.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>Neueste Version im Kanal, wenn sie neuer als die installierte ist, sonst null.</summary>
    public string? Newer(OfficeDto office)
        => office.Channel is { } c && _latest.TryGetValue(c, out var latest) && Version.TryParse(office.Version, out var installed) && Version.Parse(latest) > installed ? latest : null;

    /// <summary>„Microsoft 365 (Aktueller Kanal, 64 Bit)“</summary>
    internal static string Name(OfficeDto office)
    {
        var products = office.Products.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var name = products.Any(p => p.StartsWith("O365", StringComparison.OrdinalIgnoreCase) || p.StartsWith("M365", StringComparison.OrdinalIgnoreCase)) ? "Microsoft 365"
            : products.Select(p => Regex.Match(p, "20(19|2[0-9])")).FirstOrDefault(m => m.Success) is { } year ? "Microsoft Office " + year.Value : "Microsoft Office";
        var channel = office.Channel is null ? "eigene Update-Quelle" : Channels.GetValueOrDefault(office.Channel, "unbekannter Kanal");
        return $"{name} ({channel}{(office.Architecture switch { "x64" => ", 64 Bit", "x86" => ", 32 Bit", _ => "" })})";
    }

    private static string? Blocked(OfficeDto office) => office.Blocked switch
    {
        "policy" => "Eine Gruppenrichtlinie schaltet Office-Updates ab. Bastion ändert daran nichts.",
        "off" => "Updates sind in Office abgeschaltet. Bastion ändert daran nichts.",
        _ => null,
    };

    /// <summary>Ergänzt die Live-Antwort bzw. den gespeicherten Stand um Office: veraltet als Update, sonst als Zeile unter „Weitere Quellen“.</summary>
    public UpdateStateDto Apply(UpdateStateDto state)
    {
        if (state.Office is not { } office) return state;
        var (newer, name, blocked) = (Newer(office), Name(office), Blocked(office));
        if (newer is not null && blocked is null)
            return state with
            {
                Available = [.. state.Available, new UpdateDto($"{Source}:{Id}", name, null, "Microsoft 365 / Office", null, null, "available", null, false, Source, office.Version, newer)],
                Apps = [.. state.Apps ?? [], App(office, newer)],
            };
        var note = blocked ?? (office.Channel is null ? "Office holt seine Updates von einer eigenen Quelle, deshalb ist die neueste Version nicht bekannt."
            : _latest.ContainsKey(office.Channel) ? "Aktuell in diesem Kanal." : "Die neueste Version in diesem Kanal ist gerade nicht bekannt.");
        return state with
        {
            Extras = [.. state.Extras ?? [], new ExtraUpdateDto($"{Source}:{Id}", name, Source, office.Version, newer, null, note)],
            Apps = newer is null ? state.Apps : [.. state.Apps ?? [], App(office, newer)],
        };
    }

    /// <summary>Ergänzt das Inventar, damit veraltetes Office im Cockpit und unter „Software-Updates“ mitzählt.</summary>
    public AgentHealthDto Apply(AgentHealthDto health)
    {
        // Vor dem ersten Suchlauf gibt es noch keine Liste, der letzte Stand gilt dann weiter.
        if (health.Office is not { } office || health.AppUpdateList is not { } list || Newer(office) is not { } newer || list.Any(a => a.Source == Source)) return health;
        return health with { AppUpdateList = [.. list, App(office, newer)], AppUpdates = (health.AppUpdates ?? 0) + 1 };
    }

    private static AppVersionDto App(OfficeDto office, string newer) => new("Microsoft 365 / Office", Id, office.Version, newer, Source);
}
