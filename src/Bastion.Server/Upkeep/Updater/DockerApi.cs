using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Bastion.Server.Upkeep.Updater;

/// <summary>Das Wenige der Docker-Schnittstelle, das ein Update braucht, über den eingebundenen Socket.</summary>
internal sealed partial class DockerApi : IDisposable
{
    private readonly HttpClient _http;
    private string _prefix = "";

    public DockerApi(string socket) => _http = new(new SocketsHttpHandler
    {
        ConnectCallback = async (_, ct) =>
        {
            var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try { await s.ConnectAsync(new UnixDomainSocketEndPoint(socket), ct); return new NetworkStream(s, ownsSocket: true); }
            catch { s.Dispose(); throw; }
        },
        UseProxy = false,
    }) { BaseAddress = new("http://docker"), Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Fragt die höchste Version ab, die der Dienst versteht. Ohne Angabe nähme er immer seine neueste.</summary>
    public async Task ConnectAsync(CancellationToken ct)
    {
        var version = (await GetAsync("/version", ct))?["ApiVersion"]?.GetValue<string>();
        _prefix = Version.TryParse(version, out var v) ? "/v" + (v > new Version(1, 48) ? "1.48" : version) : "";
    }

    /// <summary>Kennung des eigenen Containers. Der Hostname zeigt sie nur, solange niemand einen eigenen vergeben hat.</summary>
    public static string OwnId()
    {
        try { if (OwnPath().Match(File.ReadAllText("/proc/self/mountinfo")) is { Success: true } m) return m.Groups[1].Value; } catch (IOException) { }
        return Environment.MachineName;
    }

    [GeneratedRegex("/containers/([0-9a-f]{64})/")]
    private static partial Regex OwnPath();

    private async Task<JsonNode?> SendAsync(HttpMethod method, string path, JsonNode? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, _prefix + path);
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (response.StatusCode == HttpStatusCode.NotModified) return null;
        if (!response.IsSuccessStatusCode) throw new DockerException(response.StatusCode, Message(text) ?? $"{(int)response.StatusCode}");
        return text.Length > 0 && text[0] is '{' or '[' ? JsonNode.Parse(text) : null;
    }

    private static string? Message(string text)
    {
        try { return JsonNode.Parse(text)?["message"]?.GetValue<string>(); } catch (System.Text.Json.JsonException) { return text.Length > 0 ? text : null; }
    }

    public Task<JsonNode?> GetAsync(string path, CancellationToken ct) => SendAsync(HttpMethod.Get, path, null, ct);
    public Task<JsonNode?> PostAsync(string path, JsonNode? body, CancellationToken ct) => SendAsync(HttpMethod.Post, path, body, ct);
    public Task<JsonNode?> DeleteAsync(string path, CancellationToken ct) => SendAsync(HttpMethod.Delete, path, null, ct);

    /// <summary>Nach einem misslungenen Update zeigt die Marke, etwa „latest“, wieder auf das alte Image. Sonst nähme das nächste „up“ doch das neue.</summary>
    public async Task TagBackAsync(string image)
    {
        var (repository, tag) = UpdateService.Split(image);
        try { await PostAsync($"/images/{UpdateService.Before}:{UpdateService.BeforeTag}/tag?repo={Uri.EscapeDataString(repository)}&tag={Uri.EscapeDataString(tag ?? "latest")}", null, default); }
        catch (Exception ex) when (ex is DockerException or HttpRequestException) { }
    }

    /// <summary>Lädt ein Image. Docker meldet Fehler dabei erst im Verlauf, mit Status 200.</summary>
    public async Task PullAsync(string image, string tag, Action<int?> percent, CancellationToken ct)
    {
        using var response = await _http.SendAsync(new(HttpMethod.Post, $"{_prefix}/images/create?fromImage={Uri.EscapeDataString(image)}&tag={Uri.EscapeDataString(tag)}"), HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw new DockerException(response.StatusCode, Message(await response.Content.ReadAsStringAsync(ct)) ?? "");
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
        var layers = new Dictionary<string, (long Done, long Total)>();
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line.Length == 0) continue;
            var step = JsonNode.Parse(line);
            if (step?["error"]?.GetValue<string>() is { } error) throw new DockerException(HttpStatusCode.OK, error);
            if (step?["id"]?.GetValue<string>() is not { } id) continue;
            if (step["progressDetail"]?["total"]?.GetValue<long>() is { } total and > 0 && step["status"]?.GetValue<string>() == "Downloading") layers[id] = (step["progressDetail"]!["current"]?.GetValue<long>() ?? 0, total);
            else if (layers.TryGetValue(id, out var l) && step["status"]?.GetValue<string>() is "Download complete" or "Pull complete") layers[id] = (l.Total, l.Total);
            if (layers.Count > 0) percent((int)Math.Min(99, layers.Values.Sum(x => x.Done) * 100 / layers.Values.Sum(x => x.Total)));
        }
    }

    /// <summary>Die letzten Zeilen eines Containers. Ohne Terminal steckt vor jedem Stück ein Kopf aus acht Bytes.</summary>
    public async Task<string> LogsAsync(string id, int lines, CancellationToken ct)
    {
        var data = await _http.GetByteArrayAsync($"{_prefix}/containers/{id}/logs?stdout=1&stderr=1&tail={lines}", ct);
        var text = new StringBuilder();
        for (var at = 0; at + 8 <= data.Length && data[at] <= 2;)
        {
            var length = (data[at + 4] << 24) | (data[at + 5] << 16) | (data[at + 6] << 8) | data[at + 7];
            if (length < 0 || length > data.Length - at - 8) break;
            text.Append(Encoding.UTF8.GetString(data, at + 8, length));
            at += 8 + length;
        }
        return text.Length > 0 ? text.ToString() : Encoding.UTF8.GetString(data);
    }

    public void Dispose() => _http.Dispose();
}

internal sealed class DockerException(HttpStatusCode status, string message) : Exception(message) { public HttpStatusCode Status { get; } = status; }
