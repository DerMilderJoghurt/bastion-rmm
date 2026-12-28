using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices.Vmware;

/// <param name="State">Siehe <see cref="SshStates"/>.</param>
/// <param name="Problem">Warum der ganze Auftrag nicht ging. Einzelne Fehler stehen bei den Antworten.</param>
/// <param name="Replies">Je Aufruf eine Antwort, in derselben Reihenfolge.</param>
/// <param name="Certificate">Zertifikat, das sich gezeigt hat.</param>
public sealed record VimAnswer(string State, string? Problem, VimAbout? About, IReadOnlyList<VimReply> Replies, string? Certificate = null, string? Ip = null, string? User = null)
{
    public bool Ok => Problem is null;
    public VimReply Reply(int index) => index < Replies.Count ? Replies[index] : new(null, "Missing", "Das Gerät hat darauf nicht geantwortet.");
    public string? FirstProblem => Problem ?? Replies.FirstOrDefault(r => !r.Ok)?.Problem;
}

/// <summary>
/// Spricht mit ESXi und vCenter (ab 0.105.0). Der Weg führt über das Gerät mit Agent, das den Host überwacht. Jeder Auftrag meldet sich an und am Ende wieder ab.
/// Zugangsdaten, Aufrufe und Antworten stehen nie im Log.
/// </summary>
public sealed class VimClient(IServiceScopeFactory scopes, AgentActionService actions, NetworkDeviceSecrets secrets, LanguageStore languages, TimeProvider time, ILogger<VimClient> logger)
{
    /// <summary>Sagt dem Server, welche Agent-Version es braucht.</summary>
    public const string Mark = "soap";
    /// <summary>ESXi sperrt ein Konto nach fünf falschen Versuchen. Von selbst probiert Bastion es darum nur einmal in der Stunde wieder.</summary>
    private static readonly TimeSpan LoginPause = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<(string Host, int Port, Guid Agent), VimAbout> _about = new();
    private readonly ConcurrentDictionary<Guid, (string? Secrets, DateTimeOffset Until, VimAnswer Answer)> _blocked = new();
    private readonly ConcurrentDictionary<Guid, string> _offered = new();

    /// <summary>Anderer Weg zum Host, nur für die Tests.</summary>
    internal Func<IReadOnlyDictionary<string, string>, Task<AgentActionResult>>? Route { get; init; }

    /// <summary>Anderes Zertifikat, das der Host zuletzt gezeigt hat und das noch niemand angenommen hat.</summary>
    public string? Offered(Guid device) => _offered.GetValueOrDefault(device);

    /// <param name="calls">Die Aufrufe nach der Anmeldung. Was es dort gibt, steht in <see cref="VimAbout"/>.</param>
    /// <param name="manual">Jemand wartet darauf, dann auch nach einer falschen Anmeldung noch einmal versuchen.</param>
    public async Task<VimAnswer> RunAsync(NetworkDeviceEntity device, Func<VimAbout, IReadOnlyList<RestCall>> calls, CancellationToken ct, string user = "Bastion", bool manual = false, string action = Vim.Action)
    {
        if (secrets.Vmware(device) is not { } access) return new(SshStates.Monitor, "VMware ist an diesem Gerät ausgeschaltet.", null, []);
        if (device.MonitorId is not { } agent) return new(SshStates.Monitor, "Es ist kein Gerät ausgewählt, das dieses hier überwacht.", null, []);
        if (!manual && _blocked.TryGetValue(device.Id, out var block) && block.Secrets == device.Secrets && block.Until > time.GetUtcNow()) return block.Answer;
        var answer = await AskAsync(agent, device.Host, access with { Soap = action }, calls, ct, user);
        if (answer.State == SshStates.Login) _blocked[device.Id] = (device.Secrets, time.GetUtcNow() + LoginPause, answer); else _blocked.TryRemove(device.Id, out _);
        if (answer.State == SshStates.HostKey && answer.Certificate is { } other) _offered[device.Id] = other;
        else if (answer.Ok) _offered.TryRemove(device.Id, out _);
        if (!answer.Ok) logger.LogInformation("VMware {Name}: {State}, {Problem}", AuditLog.OneLine(device.Name), answer.State, AuditLog.OneLine(answer.Problem));
        else if (answer.Replies.Where(r => !r.Ok).Select(r => r.Fault).Distinct().ToList() is { Count: > 0 } faults) logger.LogDebug("VMware {Name}: {Count} Aufrufe, Fehler {Faults}", AuditLog.OneLine(device.Name), answer.Replies.Count, AuditLog.OneLine(string.Join(", ", faults)));
        if (answer is { Ok: true, Certificate: { } certificate } && access.Certificate is null)
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<BastionDbContext>().NetworkDevices.Where(d => d.Id == device.Id && d.Host == device.Host && d.VmwarePort == device.VmwarePort && d.VmwareCertificate == null)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.VmwareCertificate, certificate), CancellationToken.None);
            device.VmwareCertificate = certificate;
        }
        return answer;
    }

    /// <summary>Auftrag mit eigenen Angaben, etwa für den Verbindungstest. Merkt sich nichts zum Gerät.</summary>
    public async Task<VimAnswer> AskAsync(Guid agent, string host, RestAccess access, Func<VimAbout, IReadOnlyList<RestCall>> calls, CancellationToken ct, string user = "Bastion")
    {
        var key = (host, access.Port, agent);
        if (!_about.TryGetValue(key, out var about))
        {
            var (first, failed) = await SendAsync(agent, host, access, [VimAbout.Question], user, ct);
            if (failed is not null) return failed;
            var hello = Vim.Parse(first!.Results.ElementAtOrDefault(0));
            if (VimAbout.Read(hello) is not { } found) return new(SshStates.Failed, hello.Problem ?? "Dort antwortet kein ESXi und kein vCenter. Stimmt der Port?", null, [], first.Certificate, first.Ip);
            if (found.Major < 6) return new(SshStates.Failed, $"{found.Product} {found.Version} ist zu alt. Bastion braucht mindestens Version 6.0.", null, [], first.Certificate, first.Ip);
            _about[key] = about = found;
        }
        var german = languages.Default is Language.GermanCode or LanguageStore.Browser;
        List<RestCall> all =
        [
            Vim.Call("Login", about.Session, Vim.Tag("userName", access.User) + Vim.Tag("password", access.Password ?? ""), must: true),
            // Kennt der Host die Sprache nicht, antwortet er englisch.
            Vim.Call("SetLocale", about.Session, Vim.Tag("locale", german ? "de" : "en")), .. calls(about), Vim.Call("Logout", about.Session),
        ];
        var (answer, wrong) = await SendAsync(agent, host, access, all, user, ct);
        if (wrong is not null && answer?.Results.Count is null or 0) { _about.TryRemove(key, out _); return wrong!; }
        var login = Vim.Parse(answer!.Results.ElementAtOrDefault(0));
        if (!login.Ok)
        {
            // Nach einem Update des Hosts kann die gemerkte Kennung falsch sein.
            _about.TryRemove(key, out _);
            return new(login.Fault == "InvalidLogin" ? SshStates.Login : SshStates.Failed, login.Problem, about, [], answer.Certificate, answer.Ip);
        }
        var replies = answer.Results.Skip(2).Take(all.Count - 3).Select(Vim.Parse).ToList();
        return new(answer.State, wrong is not null && replies.Count < all.Count - 3 ? wrong.Problem : null, about, replies, answer.Certificate, answer.Ip, login.Values.FirstOrDefault().Text("userName"));
    }

    /// <returns>Die Antwort und, wenn nicht alles durchkam, warum.</returns>
    private async Task<(RestAnswer? Answer, VimAnswer? Problem)> SendAsync(Guid agent, string host, RestAccess access, IReadOnlyList<RestCall> calls, string user, CancellationToken ct)
    {
        var order = new Dictionary<string, string> { ["op"] = Mark, ["order"] = JsonSerializer.Serialize(new RestOrder(host, access with { Soap = access.Soap ?? Vim.Action }, calls)) };
        var result = Route is { } route ? await route(order) : await actions.RunAsync(agent, AgentActions.Rest, order, user, ct);
        if (Zipped.Unpack<RestAnswer>(result.Output, RestCalls.SoapMaxTotal * 3) is not { State: not null, Results: not null } answer) return (null, new(SshStates.Monitor, result.Ok ? "Die Antwort des überwachenden Geräts war nicht lesbar." : result.Message, null, []));
        return (answer, answer.State == SshStates.Ok ? null : new(answer.State, answer.Message, null, [], answer.Certificate, answer.Ip));
    }

    public async Task<bool> AcceptAsync(NetworkDeviceEntity device, string certificate, CancellationToken ct)
    {
        if (Offered(device.Id) != certificate) return false;
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<BastionDbContext>().NetworkDevices.Where(d => d.Id == device.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.VmwareCertificate, certificate), ct);
        device.VmwareCertificate = certificate;
        _offered.TryRemove(device.Id, out _);
        return true;
    }
}
