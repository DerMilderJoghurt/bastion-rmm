using System.Text.Json;
using Bastion.Agent.Actions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Roles;

/// <summary>
/// Ein Dienst, den Windows mit eigenen PowerShell-Befehlen verwaltet. Das Skript liegt unter Roles/Scripts, davor kommt immer head.ps1 und danach tail.ps1.
/// Die Werte eines Auftrags stehen nie im Skript, siehe <see cref="PowerShellRunner.RunLongAsync"/>.
/// </summary>
internal class PowerShellService(ServerService service, Func<bool> here) : IRoleService
{
    private const string Mark = "##BASTION##";
    private static readonly TimeSpan ReadTime = TimeSpan.FromSeconds(150), AfterChange = TimeSpan.FromSeconds(60);
    /// <summary>So lange wartet der Server höchstens, siehe AgentActionService.LongTimeout.</summary>
    private static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(230);

    public ServerService Service => service;
    public virtual bool Here() => here();

    /// <summary>Anderes Programm für die Tests.</summary>
    internal string? Program { get; init; }

    internal static string Script(string key) => Resource("head") + "\n$broken = $null\ntry {\n" + Resource(key) + "\n} catch { $broken = Why $_ }\n" + Resource("tail");

    private static string Resource(string name)
    {
        using var stream = typeof(PowerShellService).Assembly.GetManifestResourceStream("roles/" + name) ?? throw new InvalidOperationException($"Das Skript „{name}“ fehlt im Agent.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public virtual async Task<ServiceStateDto> ReadAsync() => (await ExecuteAsync(null, [], new Dictionary<string, string>(), false, ReadTime)).State ?? throw new InvalidOperationException("Der Stand kam nicht an.");

    public virtual Task<RoleResult> RunAsync(RoleOrder order)
    {
        var limit = TimeSpan.FromSeconds(order.Op.Seconds);
        if (!order.Op.Query) limit += AfterChange;
        return ExecuteAsync(order.Op.Key, order.Ids, order.Values, order.Op.Query, order.Op.Long ? TimeSpan.FromSeconds(Math.Max(order.Op.Seconds, 3600)) : limit < MaxTime ? limit : MaxTime);
    }

    private async Task<RoleResult> ExecuteAsync(string? op, IReadOnlyList<string> ids, IReadOnlyDictionary<string, string> values, bool query, TimeSpan limit)
    {
        var order = JsonSerializer.Serialize(new { op, ids, values, query, limit = ServerServices.MaxRows }, JsonSerializerOptions.Web);
        PowerShellRunner.Result r;
        try { r = await PowerShellRunner.RunLongAsync(Script(service.Key), order, limit, Program); }
        catch (TimeoutException) { throw new InvalidOperationException($"„{service.Title}“ hat nicht innerhalb von {limit.TotalSeconds:0} Sekunden geantwortet."); }
        if (Read(r.Output) is { } result) return result;
        throw new InvalidOperationException(r.Error.Length > 0 ? r.Error : $"„{service.Title}“ hat nichts geantwortet (Code {r.ExitCode}).");
    }

    /// <exception cref="InvalidOperationException">Das Skript meldet, dass es gar nicht ging.</exception>
    /// <summary>Die letzte Zeile mit dem Kennzeichen. Alles davor stammt von den Befehlen selbst.</summary>
    internal static RoleResult? Read(string output)
    {
        var at = output.LastIndexOf(Mark, StringComparison.Ordinal);
        if (at < 0) return null;
        using var doc = JsonDocument.Parse(output[(at + Mark.Length)..].Split('\n')[0]);
        var root = doc.RootElement;
        if (root.TryGetProperty("broken", out var broken) && CleanText.Of(broken.GetString()) is { Length: > 0 } why) throw new InvalidOperationException(why);
        var failed = Texts(root, "failed");
        var state = root.TryGetProperty("read", out var read) && read.ValueKind == JsonValueKind.True
            ? new ServiceStateDto(Values(Part(root, "facts")), Part(root, "tables")?.EnumerateObject().ToDictionary(t => t.Name, t => Rows(t.Value)) ?? [],
                Part(root, "cut")?.EnumerateObject().Where(c => c.Value.ValueKind == JsonValueKind.Number).ToDictionary(c => c.Name, c => c.Value.GetInt32()) is { Count: > 0 } cut ? cut : null, Texts(root, "errors"))
            : null;
        var said = root.TryGetProperty("said", out var s) ? string.Join(' ', Items(s).Select(x => x.ToString())) : "";
        return new(said.Length > 0 ? said : null, state, Values(Part(root, "answer")) is { Count: > 0 } answer ? answer : null, root.TryGetProperty("rows", out var rows) ? Rows(rows) : null, failed);
    }

    private static JsonElement? Part(JsonElement root, string name) => root.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Object ? e : null;

    private static Dictionary<string, string>? Texts(JsonElement root, string name)
        => Part(root, name)?.EnumerateObject().ToDictionary(e => e.Name, e => CleanText.Of(e.Value.ToString())!) is { Count: > 0 } found ? found : null;

    /// <summary>Windows PowerShell verpackt manche Listen als { value, Count } und lässt bei einer einzelnen Zeile die Liste weg.</summary>
    private static IEnumerable<JsonElement> Items(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Array => e.EnumerateArray(),
        JsonValueKind.Object when e.TryGetProperty("value", out var inner) && e.TryGetProperty("Count", out _) => Items(inner),
        JsonValueKind.Null or JsonValueKind.Undefined => [],
        _ => [e],
    };

    private static List<Dictionary<string, object?>> Rows(JsonElement list) => [.. Items(list).Where(r => r.ValueKind == JsonValueKind.Object).Select(r => Values(r))];

    private static Dictionary<string, object?> Values(JsonElement? e)
    {
        var row = new Dictionary<string, object?>();
        if (e is not { ValueKind: JsonValueKind.Object } found) return row;
        foreach (var p in found.EnumerateObject())
            row[p.Name] = p.Value.ValueKind switch
            {
                JsonValueKind.String => CleanText.Of(p.Value.GetString()), JsonValueKind.True => true, JsonValueKind.False => false,
                JsonValueKind.Number => p.Value.TryGetInt64(out var n) ? n : p.Value.GetDouble(),
                JsonValueKind.Array => CleanText.Of(string.Join('\n', p.Value.EnumerateArray().Select(x => x.ToString()))), _ => null,
            };
        return row;
    }
}
