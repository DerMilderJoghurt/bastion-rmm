using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices;

/// <summary>
/// Führt Befehle an einem Netzwerkgerät ohne Agent aus (ab 0.83.0). Den Weg dorthin geht sein überwachendes Gerät. Bei der ersten Anmeldung merkt sich Bastion den Schlüssel
/// des Geräts, zeigt es später einen anderen, endet die Verbindung vor der Anmeldung. Befehle, Ausgaben und Zugangsdaten stehen nie im Log.
/// </summary>
public sealed class SshRunner(IServiceScopeFactory scopes, AgentActionService actions, NetworkDeviceSecrets secrets)
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();
    private readonly ConcurrentDictionary<Guid, string> _offered = new();

    /// <summary>Anderer Schlüssel, den das Gerät zuletzt gezeigt hat und den noch niemand angenommen hat.</summary>
    public string? Offered(Guid device) => _offered.GetValueOrDefault(device);

    /// <summary>Meldet sich einmal an und führt die Schritte nacheinander aus. Je Gerät läuft immer nur ein Auftrag, viele lassen nur wenige Anmeldungen zugleich zu.</summary>
    /// <param name="terminal">In ein Terminal schreiben, statt jeden Befehl einzeln auszuführen.</param>
    /// <param name="user">Wer es auslöst, für das Protokoll am überwachenden Gerät.</param>
    public async Task<SshAnswer> RunAsync(NetworkDeviceEntity device, IReadOnlyList<SshStep> steps, CancellationToken ct, bool terminal = false, string user = "Bastion")
    {
        if (secrets.Ssh(device) is not { } access) return Failed("SSH ist an diesem Gerät ausgeschaltet.");
        if (device.MonitorId is not { } agent) return Failed("Es ist kein Gerät ausgewählt, das dieses hier überwacht.");
        var gate = _gates.GetOrAdd(device.Id, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var answer = await AskAsync(agent, new(device.Host, access, steps, terminal), ct, user);
            if (answer.State == SshStates.HostKey && answer.HostKey is { } other) _offered[device.Id] = other;
            else if (answer.State == SshStates.Ok) _offered.TryRemove(device.Id, out _);
            if (answer is { State: SshStates.Ok, HostKey: { } key } && access.HostKey is null) await RememberAsync(device, key);
            return answer;
        }
        finally { gate.Release(); }
    }

    /// <summary>Auftrag mit eigenen Angaben, etwa für den Verbindungstest. Merkt sich nichts.</summary>
    public async Task<SshAnswer> AskAsync(Guid agent, SshOrder order, CancellationToken ct, string user = "Bastion")
    {
        var result = await actions.RunAsync(agent, AgentActions.Ssh, new Dictionary<string, string> { ["order"] = JsonSerializer.Serialize(order) }, user, ct);
        if (SshAnswer.Unpack(result.Output) is not { } answer) return Failed(result.Ok ? "Die Antwort des überwachenden Geräts war nicht lesbar." : result.Message);
        return answer with { HostKey = Clip(answer.HostKey, 160), Software = Clip(answer.Software, 255), Banner = answer.Banner is { } b ? Clean(b) : null, Results = [.. answer.Results.Select(r => r with { Output = Clean(r.Output), Error = Clip(r.Error, 500) })] };
    }

    /// <summary>„Neuen Schlüssel annehmen“. Gilt nur für den Schlüssel, den der Benutzer gesehen hat.</summary>
    public async Task<bool> AcceptAsync(NetworkDeviceEntity device, string key, CancellationToken ct)
    {
        if (Offered(device.Id) != key) return false;
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<BastionDbContext>().NetworkDevices.Where(d => d.Id == device.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.SshHostKey, key), ct);
        device.SshHostKey = key;
        _offered.TryRemove(device.Id, out _);
        return true;
    }

    private async Task RememberAsync(NetworkDeviceEntity device, string key)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        // Wer die Adresse inzwischen geändert hat, meint ein anderes Gerät.
        await db.NetworkDevices.Where(d => d.Id == device.Id && d.Host == device.Host && d.SshPort == device.SshPort && d.SshHostKey == null).ExecuteUpdateAsync(s => s.SetProperty(d => d.SshHostKey, key));
        device.SshHostKey = key;
    }

    private static SshAnswer Failed(string message) => new(SshStates.Monitor, message, null, null, null, []);
    private static string Clean(string? text) => (text ?? "").Replace("\0", "");
    private static string? Clip(string? text, int max) => CleanText.Of(text) is { Length: > 0 } t ? t.Length > max ? t[..max] : t : null;
}
