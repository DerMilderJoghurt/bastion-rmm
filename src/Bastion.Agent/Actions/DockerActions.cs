using System.Globalization;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Docker über die Engine-API am Unix-Socket, ohne docker-CLI (ab 0.22.0).</summary>
public static partial class DockerActions
{
    public static readonly string[] Ops = ["start", "stop", "restart", "pause", "unpause"];

    [GeneratedRegex("^[0-9a-f]{12,64}$")]
    private static partial Regex IdPattern();

    internal static string? Socket() => File.Exists("/var/run/docker.sock") ? "/var/run/docker.sock" : File.Exists("/run/docker.sock") ? "/run/docker.sock" : null;

    internal static HttpClient Client(string socket, TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, ct) =>
            {
                var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try { await s.ConnectAsync(new UnixDomainSocketEndPoint(socket), ct); return new NetworkStream(s, ownsSocket: true); }
                catch { s.Dispose(); throw; }
            },
        };
        return new HttpClient(handler) { BaseAddress = new Uri("http://docker/v1.41/"), Timeout = timeout };
    }

    internal sealed record Port(string? IP, int PrivatePort, int? PublicPort, string? Type);
    private sealed record Summary(string Id, string[]? Names, string? Image, string? State, string? Status, long Created, Port[]? Ports, Dictionary<string, string>? Labels);

    public static async Task<AgentActionResult> ListAsync()
    {
        if (Socket() is not { } socket) return new AgentActionResult(false, "Docker läuft auf diesem Gerät nicht.");
        using var http = Client(socket, TimeSpan.FromSeconds(40));
        List<Summary> list;
        try { list = await http.GetFromJsonAsync<List<Summary>>("containers/json?all=1", JsonSerializerOptions.Web) ?? []; }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or TaskCanceledException or JsonException)
        { return new AgentActionResult(false, "Docker antwortet nicht: " + ex.Message); }

        // Auslastung der laufenden Container parallel holen (Docker braucht dafür je ca. 1 Sekunde).
        using var gate = new SemaphoreSlim(8);
        var stats = await Task.WhenAll(list.Select(async c =>
        {
            if (c.State != "running") return ((double?)null, (long?)null, (long?)null);
            await gate.WaitAsync();
            try { return await StatsAsync(http, c.Id); }
            finally { gate.Release(); }
        }));
        var health = list.Select(c => HealthOf(c.Status)).ToList();
        var result = list.Select((c, i) => new ContainerDto(
            c.Id[..Math.Min(12, c.Id.Length)],
            (c.Names?.FirstOrDefault() ?? c.Id[..12]).TrimStart('/'),
            c.Image ?? "",
            c.State ?? "unknown",
            c.Status ?? "",
            FormatPorts(c.Ports),
            c.Created > 0 ? DateTimeOffset.FromUnixTimeSeconds(c.Created) : null,
            stats[i].Item1, stats[i].Item2, stats[i].Item3,
            c.Labels?.GetValueOrDefault("com.docker.compose.project"),
            health[i])).OrderBy(c => c.Project ?? "~").ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var json = JsonSerializer.Serialize(result, JsonSerializerOptions.Web);
        return json.Length > AgentActions.MaxOutputChars
            ? new AgentActionResult(false, $"Zu viele Container ({result.Count}) für eine Antwort.")
            : new AgentActionResult(true, $"{result.Count} Container", json);
    }

    internal static string? HealthOf(string? status)
        => status is null ? null : status.Contains("(healthy)") ? "healthy" : status.Contains("(unhealthy)") ? "unhealthy" : status.Contains("health: starting") ? "starting" : null;

    internal static List<string> FormatPorts(Port[]? ports)
        => (ports ?? []).Where(p => p.PublicPort is not null)
            .Select(p => $"{(string.IsNullOrEmpty(p.IP) || p.IP is "0.0.0.0" or "::" ? "" : (p.IP.Contains(':') ? $"[{p.IP}]" : p.IP) + ":")}{p.PublicPort}→{p.PrivatePort}/{p.Type}")
            .Distinct().Take(12).ToList();

    private static async Task<(double?, long?, long?)> StatsAsync(HttpClient http, string id)
    {
        try
        {
            using var doc = JsonDocument.Parse(await http.GetStringAsync($"containers/{id}/stats?stream=false"));
            var r = doc.RootElement;
            double? cpu = null;
            if (r.TryGetProperty("cpu_stats", out var cs) && r.TryGetProperty("precpu_stats", out var ps))
            {
                var total = cs.GetProperty("cpu_usage").GetProperty("total_usage").GetDouble() - ps.GetProperty("cpu_usage").GetProperty("total_usage").GetDouble();
                var sys = (cs.TryGetProperty("system_cpu_usage", out var a) ? a.GetDouble() : 0) - (ps.TryGetProperty("system_cpu_usage", out var b) ? b.GetDouble() : 0);
                var cpus = cs.TryGetProperty("online_cpus", out var oc) ? oc.GetInt32() : 1;
                if (sys > 0 && total >= 0) cpu = Math.Round(total / sys * cpus * 100, 1);
            }
            long? mem = null, limit = null;
            if (r.TryGetProperty("memory_stats", out var ms) && ms.TryGetProperty("usage", out var u))
            {
                mem = u.GetInt64();
                // Wie „docker stats“: Seitencache abziehen.
                if (ms.TryGetProperty("stats", out var st) && st.TryGetProperty("inactive_file", out var inf)) mem -= inf.GetInt64();
                if (ms.TryGetProperty("limit", out var l)) limit = l.GetInt64();
            }
            return (cpu, mem, limit);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException or TaskCanceledException)
        {
            return (null, null, null);
        }
    }

    internal static string? Validate(IReadOnlyDictionary<string, string> args, out string id, out string op)
    {
        id = args.TryGetValue("id", out var i) ? i : "";
        op = args.TryGetValue("op", out var o) ? o : "";
        if (!IdPattern().IsMatch(id)) return "Ungültiger Container.";
        if (!Ops.Contains(op)) return "Unbekannte Aktion.";
        return null;
    }

    public static async Task<AgentActionResult> ActionAsync(IReadOnlyDictionary<string, string> args)
    {
        if (Validate(args, out var id, out var op) is { } error) return new AgentActionResult(false, error);
        if (Socket() is not { } socket) return new AgentActionResult(false, "Docker läuft auf diesem Gerät nicht.");
        using var http = Client(socket, TimeSpan.FromSeconds(40));
        try
        {
            using var res = await http.PostAsync($"containers/{id}/{op}" + (op is "stop" or "restart" ? "?t=20" : ""), null);
            if ((int)res.StatusCode is 204 or 304) return new AgentActionResult(true, op switch
            {
                "start" => "Container gestartet.", "stop" => "Container gestoppt.", "restart" => "Container neu gestartet.",
                "pause" => "Container angehalten.", _ => "Container fortgesetzt.",
            });
            var body = await res.Content.ReadAsStringAsync();
            var message = body.Contains("\"message\"") ? JsonDocument.Parse(body).RootElement.GetProperty("message").GetString() : body;
            return new AgentActionResult(false, $"Docker meldet {(int)res.StatusCode}: {message}");
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or TaskCanceledException or JsonException)
        { return new AgentActionResult(false, "Docker antwortet nicht: " + ex.Message); }
    }

    public static async Task<AgentActionResult> LogsAsync(IReadOnlyDictionary<string, string> args)
    {
        var id = args.TryGetValue("id", out var i) ? i : "";
        if (!IdPattern().IsMatch(id)) return new AgentActionResult(false, "Ungültiger Container.");
        var tail = args.TryGetValue("tail", out var t) && int.TryParse(t, out var n) ? Math.Clamp(n, 10, 2000) : 300;
        if (Socket() is not { } socket) return new AgentActionResult(false, "Docker läuft auf diesem Gerät nicht.");
        using var http = Client(socket, TimeSpan.FromSeconds(30));
        try
        {
            var bytes = await http.GetByteArrayAsync($"containers/{id}/logs?stdout=1&stderr=1&timestamps=1&tail={tail.ToString(CultureInfo.InvariantCulture)}");
            var text = Demux(bytes);
            if (text.Length > AgentActions.MaxOutputChars) text = text[^AgentActions.MaxOutputChars..];
            return new AgentActionResult(true, $"{tail} Zeilen", JsonSerializer.Serialize(text));
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or TaskCanceledException)
        { return new AgentActionResult(false, "Docker antwortet nicht: " + ex.Message); }
    }

    /// <summary>Docker-Logs ohne TTY kommen in Rahmen (8 Byte Kopf: Stream, 3 x 0, Länge big endian).</summary>
    internal static string Demux(byte[] data)
    {
        if (data.Length < 8 || data[0] > 2 || data[1] != 0 || data[2] != 0 || data[3] != 0) return Encoding.UTF8.GetString(data);
        var sb = new StringBuilder();
        var pos = 0;
        while (pos + 8 <= data.Length)
        {
            var len = (data[pos + 4] << 24) | (data[pos + 5] << 16) | (data[pos + 6] << 8) | data[pos + 7];
            pos += 8;
            if (len < 0 || pos + len > data.Length) break;
            sb.Append(Encoding.UTF8.GetString(data, pos, len));
            pos += len;
        }
        return sb.ToString();
    }
}
