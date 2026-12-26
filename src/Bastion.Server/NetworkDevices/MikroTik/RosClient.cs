using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices.MikroTik;

using Rows = List<Dictionary<string, string>>;

/// <summary>Auftrag an einen Router: entweder eine Abfrage oder ein Befehl.</summary>
public sealed record RosJob(RosQuery? Query = null, RosCommand? Command = null)
{
    public static implicit operator RosJob(RosQuery q) => new(q);
    public static implicit operator RosJob(RosCommand c) => new(null, c);
}

/// <param name="Rows">Bei Abfragen, null = das Menü gibt es hier nicht.</param>
/// <param name="Problem">Warum der Befehl nicht ging.</param>
/// <param name="Output">Was ein Befehl ausgegeben hat.</param>
public sealed record RosResult(Rows? Rows, string? Problem = null, string? Output = null);

/// <param name="Via">rest oder ssh, null = keiner von beiden kam durch.</param>
/// <param name="Problem">Warum der Auftrag nicht ging. Einzelne Fehler stehen bei den Ergebnissen.</param>
public sealed record RosAnswer(string? Via, string? Problem, IReadOnlyList<RosResult> Results)
{
    public string? FirstProblem => Problem ?? Results.FirstOrDefault(r => r.Problem is not null)?.Problem;
}

/// <summary>
/// Spricht mit RouterOS (ab 0.83.0). REST geht vor, weil es schneller ist und den Router weniger belastet. Kommt es nicht durch, geht es über SSH weiter,
/// sofern beides eingeschaltet ist. Zugangsdaten, Befehle und Antworten stehen nie im Log.
/// </summary>
public sealed class RosClient(IServiceScopeFactory scopes, AgentActionService actions, NetworkDeviceSecrets secrets, SshRunner ssh)
{
    public const string RestVia = "rest", SshVia = "ssh";
    private const int SshParts = 60;
    private readonly ConcurrentDictionary<Guid, string> _offered = new();

    /// <summary>Anderes Zertifikat, das der Router zuletzt gezeigt hat und das noch niemand angenommen hat.</summary>
    public string? Offered(Guid device) => _offered.GetValueOrDefault(device);

    /// <param name="via">Nur diesen Weg benutzen.</param>
    public async Task<RosAnswer> RunAsync(NetworkDeviceEntity device, IReadOnlyList<RosJob> jobs, CancellationToken ct, string user = "Bastion", string? via = null)
    {
        if (device.MonitorId is null) return new(null, "Es ist kein Gerät ausgewählt, das dieses hier überwacht.", []);
        string? first = null;
        if (device.Rest && via != SshVia)
        {
            var (answer, sent) = await RestAsync(device, jobs, ct, user);
            // Kam etwas an, darf derselbe Befehl nicht ein zweites Mal über den anderen Weg laufen.
            if (answer.Problem is null || sent && jobs.Any(j => j.Command is not null) || !device.Ssh || via == RestVia) return answer;
            first = answer.Problem;
        }
        if (!device.Ssh) return new(null, "Weder REST noch SSH ist an diesem Gerät eingeschaltet.", []);
        var over = await SshAsync(device, jobs, ct, user);
        return over.Problem is not null && first is not null ? over with { Problem = $"REST: {first} SSH: {over.Problem}" } : over;
    }

    /// <summary>Ein einzelner Befehl.</summary>
    /// <returns>Fehlertext oder null.</returns>
    public async Task<string?> DoAsync(NetworkDeviceEntity device, RosCommand command, CancellationToken ct, string user = "Bastion") => (await RunAsync(device, [command], ct, user)).FirstProblem;

    public async Task<Rows?> ReadAsync(NetworkDeviceEntity device, RosQuery query, CancellationToken ct) => (await RunAsync(device, [query], ct)).Results.FirstOrDefault()?.Rows;

    // ---- REST ----
    private async Task<(RosAnswer Answer, bool Sent)> RestAsync(NetworkDeviceEntity device, IReadOnlyList<RosJob> jobs, CancellationToken ct, string user)
    {
        var results = new List<RosResult>();
        foreach (var part in jobs.Chunk(RestCalls.MaxCalls))
        {
            var answer = await CallAsync(device, [.. part.Select(j => j.Query is { } q ? Ros.Rest(q) : Ros.Rest(j.Command!))], ct, user);
            for (var i = 0; i < part.Length && i < answer.Results.Count; i++)
            {
                var r = answer.Results[i];
                results.Add(part[i].Query is { } q ? new(Ros.Parse(q, r)) : Ros.Ended(part[i].Command!, r) is var (text, problem) ? new(null, problem, text) : null!);
            }
            if (answer.State != SshStates.Ok) return (new(null, answer.Message, results), results.Count > 0);
        }
        return (new(RestVia, null, results), true);
    }

    /// <summary>Aufrufe, wie sie sind. Ist es kein RouterOS 7, sagt die Antwort das.</summary>
    public async Task<RestAnswer> CallAsync(NetworkDeviceEntity device, IReadOnlyList<RestCall> calls, CancellationToken ct, string user = "Bastion")
    {
        if (secrets.Rest(device) is not { } access || device.MonitorId is not { } agent) return new(SshStates.Monitor, "REST ist an diesem Gerät ausgeschaltet.", null, null, []);
        var answer = await AskAsync(agent, new(device.Host, access, calls), ct, user);
        if (answer.State == SshStates.HostKey && answer.Certificate is { } other) _offered[device.Id] = other;
        else if (answer.State == SshStates.Ok) _offered.TryRemove(device.Id, out _);
        if (answer is { State: SshStates.Ok, Certificate: { } certificate } && access.Certificate is null)
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<BastionDbContext>().NetworkDevices.Where(d => d.Id == device.Id && d.Host == device.Host && d.RestPort == device.RestPort && d.RestCertificate == null).ExecuteUpdateAsync(s => s.SetProperty(d => d.RestCertificate, certificate), CancellationToken.None);
            device.RestCertificate = certificate;
        }
        return answer;
    }

    /// <summary>Auftrag mit eigenen Angaben, etwa für den Verbindungstest. Merkt sich nichts.</summary>
    public async Task<RestAnswer> AskAsync(Guid agent, RestOrder order, CancellationToken ct, string user = "Bastion")
    {
        var result = await actions.RunAsync(agent, AgentActions.Rest, new Dictionary<string, string> { ["order"] = JsonSerializer.Serialize(order) }, user, ct);
        if (Zipped.Unpack<RestAnswer>(result.Output, RestCalls.MaxTotal * 6) is not { State: not null, Results: not null } answer) return new(SshStates.Monitor, result.Ok ? "Die Antwort des überwachenden Geräts war nicht lesbar." : result.Message, null, null, []);
        // Ohne diese Schnittstelle antwortet die Weboberfläche mit einer Seite.
        return answer.State == SshStates.Ok && answer.Results is [{ Status: 404 } first, ..] && !first.Body.TrimStart().StartsWith('{') ? answer with { State = SshStates.Failed, Message = "Dort antwortet kein RouterOS mit REST. Das gibt es ab RouterOS 7.1.", Results = [] } : answer;
    }

    public async Task<bool> AcceptAsync(NetworkDeviceEntity device, string certificate, CancellationToken ct)
    {
        if (Offered(device.Id) != certificate) return false;
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<BastionDbContext>().NetworkDevices.Where(d => d.Id == device.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.RestCertificate, certificate), ct);
        device.RestCertificate = certificate;
        _offered.TryRemove(device.Id, out _);
        return true;
    }

    // ---- SSH ----
    private async Task<RosAnswer> SshAsync(NetworkDeviceEntity device, IReadOnlyList<RosJob> jobs, CancellationToken ct, string user)
    {
        var results = new List<RosResult>();
        foreach (var part in jobs.Chunk(SshParts))
        {
            var answer = await ssh.RunAsync(device, [.. part.Select(j => j.Query is { } q ? SshStep.Run(Ros.Cli(q), 30, 1024 * 1024) : SshStep.Run(Ros.Cli(j.Command!), j.Command!.Seconds, mayDrop: j.Command.MayDrop))], ct, user: user);
            for (var i = 0; i < part.Length && i < answer.Results.Count; i++)
            {
                var r = answer.Results[i];
                results.Add(part[i].Query is { } q ? new(Ros.Parse(q, r)) : r.Error is not null ? new(null, r.Error, r.Output) : Ros.Ended(part[i].Command!, r.Output) is var (text, problem) ? new(null, problem, text) : null!);
            }
            if (answer.State != SshStates.Ok) return new(null, answer.Message, results);
        }
        return new(SshVia, null, results);
    }

    // ---- Alles lesen ----
    /// <summary>Liest den ganzen Router über REST. Über SSH macht das der <see cref="SshReader"/>.</summary>
    public Task<SshOutcome> ReadAllAsync(NetworkDeviceEntity device, CancellationToken ct) => ReadAllAsync(calls => CallAsync(device, calls, ct));

    /// <summary>Verbindungstest mit den Eingaben aus dem Dialog.</summary>
    public Task<SshOutcome> TestAsync(Guid agent, string host, RestAccess access, CancellationToken ct) => ReadAllAsync(calls => AskAsync(agent, new(host, access, calls), ct));

    private static async Task<SshOutcome> ReadAllAsync(Func<IReadOnlyList<RestCall>, Task<RestAnswer>> call)
    {
        var answer = await call([.. RosCatalog.Regular.Select(q => Ros.Rest(q.Query))]);
        SshOutcome Ended(SshReading? reading, string? message = null) => new(new(message is null || answer.State != SshStates.Ok ? answer.State : SshStates.Failed, message ?? answer.Message, answer.Ip, answer.Certificate, null, []), reading);
        if (answer.State != SshStates.Ok) return Ended(null);
        var all = new Dictionary<string, Rows>();
        foreach (var ((key, query), i) in RosCatalog.Regular.Select((q, i) => (q, i))) if (Ros.Parse(query, answer.Results.ElementAtOrDefault(i)) is { } rows) all[key] = rows;
        var wanted = RosMonitor.All.Select(m => (Monitor: m, Names: (all.GetValueOrDefault(m.Area) ?? []).Select(r => r.Get("name")).OfType<string>().ToList())).Where(m => m.Names.Count > 0).ToList();
        if (wanted.Count > 0)
        {
            var more = await call([.. wanted.Select(m => new RestCall("POST", $"/rest/{m.Monitor.Query.Slashed}/monitor", JsonSerializer.Serialize(new Dictionary<string, string> { ["numbers"] = string.Join(',', m.Names), ["once"] = "" }), 15))]);
            foreach (var ((monitor, names), i) in wanted.Select((m, i) => (m, i)))
            {
                if (Ros.Parse(monitor.Query, more.Results.ElementAtOrDefault(i)) is not { } rows || rows.Count != names.Count) continue;
                for (var n = 0; n < rows.Count; n++) rows[n]["name"] = names[n];
                all[monitor.Key] = rows;
            }
        }
        var reading = RouterOsSystem.Read(all, DateTimeOffset.UtcNow);
        return reading is null ? Ended(null, "Die Anmeldung klappt, aber der Benutzer darf am Router nichts lesen. Ihm fehlt das Recht „read“.") : Ended(reading);
    }
}
