using System.Net.Sockets;
using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Einzelheiten zu einem Container (ab 0.68.0). Von den Umgebungsvariablen gehen nur die Namen an den Server und der Startbefehl gar nicht:
/// Beides enthält oft Kennwörter.
/// </summary>
public static partial class DockerActions
{
    public static async Task<AgentActionResult> DetailAsync(IReadOnlyDictionary<string, string> args)
    {
        var id = args.TryGetValue("id", out var i) ? i : "";
        if (!IdPattern().IsMatch(id)) return new AgentActionResult(false, "Ungültiger Container.");
        if (Socket() is not { } socket) return new AgentActionResult(false, "Docker läuft auf diesem Gerät nicht.");
        using var http = Client(socket, TimeSpan.FromSeconds(30));
        try
        {
            using var response = await http.GetAsync($"containers/{id}/json");
            if ((int)response.StatusCode == 404) return new AgentActionResult(false, "Diesen Container gibt es nicht mehr.");
            var detail = ParseDetail(await response.EnsureSuccessStatusCode().Content.ReadAsStringAsync());
            if (detail.State == "running")
            {
                var (cpu, memory, limit) = await StatsAsync(http, id);
                // Ohne eigene Grenze nennt Docker den Speicher des Geräts.
                detail = detail with { CpuPercent = cpu, MemoryBytes = memory, MemoryLimit = detail.MemoryLimit ?? limit };
            }
            return new AgentActionResult(true, detail.Name, JsonSerializer.Serialize(detail, JsonSerializerOptions.Web));
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or TaskCanceledException or JsonException)
        { return new AgentActionResult(false, "Docker antwortet nicht: " + ex.Message); }
    }

    internal static ContainerDetailDto ParseDetail(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        var (state, config, host, network) = (Get(r, "State"), Get(r, "Config"), Get(r, "HostConfig"), Get(r, "NetworkSettings"));
        var restart = Get(host, "RestartPolicy");
        var ports = new List<string>();
        foreach (var p in Members(Get(network, "Ports")))
        {
            if (p.Value.ValueKind != JsonValueKind.Array) { ports.Add($"{p.Name} (nur intern)"); continue; }
            foreach (var b in p.Value.EnumerateArray())
            {
                var ip = Str(b, "HostIp");
                ports.Add($"{(ip is null or "0.0.0.0" or "::" ? "" : (ip.Contains(':') ? $"[{ip}]" : ip) + ":")}{Str(b, "HostPort")}→{p.Name}");
            }
        }
        return new ContainerDetailDto(
            Str(r, "Id") is { } id ? id[..Math.Min(12, id.Length)] : "", (Str(r, "Name") ?? "").TrimStart('/'),
            Str(config, "Image") ?? "", Str(r, "Image") is { } image ? image.Replace("sha256:", "")[..Math.Min(12, image.Replace("sha256:", "").Length)] : null,
            Str(state, "Status") ?? "unknown", Str(Get(state, "Health"), "Status") is "none" ? null : Str(Get(state, "Health"), "Status"),
            Time(r, "Created"), Time(state, "StartedAt"), Time(state, "FinishedAt"), (int)(Num(state, "ExitCode") ?? 0), Get(state, "OOMKilled").ValueKind == JsonValueKind.True,
            Str(restart, "Name") is { } policy ? policy : "no", (int)(Num(restart, "MaximumRetryCount") ?? 0), (int)(Num(r, "RestartCount") ?? 0),
            Str(config, "Hostname"), Str(Get(config, "Labels"), "com.docker.compose.project"), Str(Get(config, "Labels"), "com.docker.compose.service"),
            Get(host, "Privileged").ValueKind == JsonValueKind.True, Str(host, "NetworkMode"),
            Num(host, "NanoCpus") is > 0 and { } nano ? nano / 1e9 : Num(host, "CpuQuota") is > 0 and { } quota ? (double)quota / (Num(host, "CpuPeriod") is > 0 and { } period ? period : 100_000) : null,
            null, null, Num(host, "Memory") is > 0 and { } limit ? limit : null,
            ports.Distinct().Take(100).ToList(),
            Members(Get(network, "Networks")).Select(n => new ContainerNetworkDto(n.Name, Str(n.Value, "IPAddress"), Str(n.Value, "GlobalIPv6Address"), Str(n.Value, "Gateway"), Str(n.Value, "MacAddress"))).Take(50).ToList(),
            Items(Get(r, "Mounts")).Select(m => new ContainerMountDto(Str(m, "Type") ?? "", Str(m, "Type") == "volume" ? Str(m, "Name") ?? Str(m, "Source") ?? "" : Str(m, "Source") ?? "",
                Str(m, "Destination") ?? "", Get(m, "RW").ValueKind != JsonValueKind.False)).OrderBy(m => m.Target, StringComparer.Ordinal).Take(100).ToList(),
            Items(Get(config, "Env")).Select(e => e.GetString()?.Split('=', 2)[0]).Where(n => !string.IsNullOrEmpty(n)).Select(n => n!).Order(StringComparer.Ordinal).Take(200).ToList());
    }

    private static JsonElement Get(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) ? v : default;
    private static string? Str(JsonElement e, string key) => Get(e, key) is { ValueKind: JsonValueKind.String } v && v.GetString() is { Length: > 0 } s ? s : null;
    private static long? Num(JsonElement e, string key) => Get(e, key) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt64(out var n) ? n : null;
    private static IEnumerable<JsonProperty> Members(JsonElement e) => e.ValueKind == JsonValueKind.Object ? e.EnumerateObject() : [];
    private static IEnumerable<JsonElement> Items(JsonElement e) => e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : [];
    /// <summary>„0001-01-01T00:00:00Z“ heißt bei Docker „noch nie“.</summary>
    private static DateTimeOffset? Time(JsonElement e, string key) => DateTimeOffset.TryParse(Str(e, key), System.Globalization.CultureInfo.InvariantCulture, out var t) && t.Year > 1 ? t : null;
}
