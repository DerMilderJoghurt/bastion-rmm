using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Firewalls;

/// <summary>
/// Verkehr je Gerät hinter einer OPNsense (ab 0.85.0). Die Firewall meldet ihre Verbindungen per NetFlow an sich selbst, der Agent darauf nimmt sie an, und Bastion holt sie jede halbe Minute ab.
/// Durchs Netz geht dabei nichts Zusätzliches. Gespeichert wird nur, wer wie viel womit übertragen hat, je fünf Minuten.
/// </summary>
public sealed class OpnFlows(IServiceScopeFactory scopes, AgentActionService actions, OpnChanges changes, AgentConnectionTracker tracker, TimeProvider time, ILogger<OpnFlows> logger) : BackgroundService
{
    private const string Local = "127.0.0.1";
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(30);
    private static readonly string Target = $"{Local}:{FlowLimits.FirewallPort}";
    private readonly FlowBook _book = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Verkehr der Firewalls konnte nicht ausgewertet werden"); }
        }
    }

    internal async Task RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var now = time.GetUtcNow();
        var rows = (await db.Firewalls.AsNoTracking().Where(f => f.Flow).Select(f => f.AgentId).ToListAsync(ct)).Where(tracker.IsConnected).ToList();
        // Gefragt wird gleichzeitig, sonst hielte eine langsame Firewall alle anderen auf.
        var answers = await Task.WhenAll(rows.Select(async id =>
        {
            var result = await actions.RunAsync(id, AgentActions.Flow, new Dictionary<string, string> { ["port"] = FlowLimits.FirewallPort.ToString(CultureInfo.InvariantCulture), ["sources"] = Local }, "Bastion", ct);
            return (Id: id, result.Message, Answer: Zipped.Unpack<FlowAnswer>(result.Output, FlowLimits.MaxBytes * 2));
        }));
        foreach (var (id, message, answer) in answers)
        {
            var problem = Clip(answer is null ? message : answer.Error);
            var packets = answer?.Packets ?? [];
            await db.Firewalls.Where(f => f.AgentId == id).ExecuteUpdateAsync(s => s.SetProperty(f => f.FlowProblem, problem).SetProperty(f => f.FlowUtc, f => packets.Count > 0 ? now : f.FlowUtc), ct);
            var (own, nets) = await PlaceAsync(db, id, ct);
            if (_book.Add(id, packets, own, nets, now, skipOwn: true) is { } done) db.FirewallFlows.Add(new() { AgentId = id, AtUtc = now, DataJson = JsonSerializer.Serialize(done.Slice) });
        }
        await db.SaveChangesAsync(ct);
        await db.FirewallFlows.Where(f => f.AtUtc < now.AddDays(-FlowBook.KeepDays)).ExecuteDeleteAsync(ct);
    }

    /// <summary>Eigene Adressen der Firewall und die IPv6-Netze, die an ihr hängen.</summary>
    private static async Task<(HashSet<string> Own, List<IPNetwork> Nets)> PlaceAsync(BastionDbContext db, Guid id, CancellationToken ct)
    {
        var rows = AreaRows.Read(await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == id && s.Kind == "opn.interfaces").Select(s => s.DataJson).FirstOrDefaultAsync(ct));
        List<string> All(string key) => [.. rows.SelectMany(r => (r.GetValueOrDefault(key) as string ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))];
        var v6 = All("ipv6");
        return ([.. All("ipv4").Concat(v6).Select(a => a.Split('/')[0])], [.. v6.Select(a => IPNetwork.TryParse(FlowSum.Net(a), out var n) ? n : (IPNetwork?)null).OfType<IPNetwork>().Where(n => n.PrefixLength is >= 32 and < 128)]);
    }

    public async Task<object> SummaryAsync(BastionDbContext db, Guid agent, int hours, CancellationToken ct)
    {
        var from = time.GetUtcNow().AddHours(-hours);
        var rows = await db.FirewallFlows.AsNoTracking().Where(f => f.AgentId == agent && f.AtUtc >= from).OrderBy(f => f.AtUtc).ToListAsync(ct);
        return FlowSum.Summary(rows.Select(r => (r.AtUtc, r.DataJson)), FlowBook.Slice, (await OpnState.LoadAsync(db, agent, ct))?.Names() ?? new Dictionary<string, string?>());
    }

    /// <summary>Stellt an der Firewall ein, dass sie ihre Verbindungen auch an den Agent meldet, oder nimmt das zurück. Was sonst eingestellt ist, bleibt.</summary>
    /// <param name="interfaces">Netze, die erfasst werden.</param>
    public async Task<ChangeResult> SwitchAsync(BastionDbContext db, AgentEntity agent, bool on, IReadOnlyCollection<string> interfaces, string user, CancellationToken ct)
    {
        var result = await changes.RunAsync(db, agent, s => Order(s, on, interfaces), false, user, ct);
        if (result.State == ChangeResult.Failed) return result;
        await db.Firewalls.Where(f => f.AgentId == agent.Id).ExecuteUpdateAsync(s => s.SetProperty(f => f.Flow, on).SetProperty(f => f.FlowProblem, (string?)null), CancellationToken.None);
        return result.State == ChangeResult.Done ? result with { Message = on ? "Eingeschaltet. Die ersten Zahlen stehen nach etwa fünf Minuten hier." : "Ausgeschaltet." } : result;
    }

    internal static (OpnOrder?, string?) Order(OpnState state, bool on, IReadOnlyCollection<string> interfaces)
    {
        if (state.Part(OpnCatalog.NetFlow.Key) is not { Rows: [var now, ..], Fields: { } fields }) return (null, "Diese Firewall kennt keine Verkehrsmeldungen.");
        var known = (fields.GetValueOrDefault("capture.interfaces")?.Options ?? []).ToDictionary(o => o[0], o => o.Length > 1 ? o[1] : o[0]);
        if (on && interfaces.Count == 0) return (null, "Bitte mindestens ein Netz wählen.");
        if (interfaces.FirstOrDefault(i => !known.ContainsKey(i)) is { } strange) return (null, $"Die Schnittstelle „{strange}“ gibt es an der Firewall nicht mehr. Bitte neu laden.");
        static List<string> List(string? text) => [.. (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
        var (targets, captured) = (List(now.GetValueOrDefault("capture.targets")), List(now.GetValueOrDefault("capture.interfaces")));
        targets.Remove(Target);
        var alone = targets.Count == 0 && now.GetValueOrDefault("collect.enable") != "1";
        // Nutzt die Firewall die Meldungen auch selbst, bleiben ihre Schnittstellen dabei.
        captured = on ? alone ? [.. interfaces] : [.. captured.Union(interfaces)] : alone ? [] : captured;
        if (on) targets.Add(Target);
        var values = new JsonObject { ["capture.targets"] = string.Join(',', targets), ["capture.interfaces"] = string.Join(',', captured), ["activeTimeout"] = on ? "60" : fields.GetValueOrDefault("activeTimeout")?.Default ?? "1800" };
        var step = new JsonObject { ["do"] = "settings", ["controller"] = OpnCatalog.ControllerClass(@"Diagnostics\Netflow"), ["set"] = "setconfig", ["form"] = "netflow", ["values"] = values };
        var apply = new JsonObject { ["do"] = "call", ["controller"] = OpnCatalog.ControllerClass(@"Diagnostics\Netflow"), ["action"] = "reconfigure", ["args"] = new JsonArray(), ["method"] = "POST" };
        return (new(on ? $"Verkehr je Gerät eingeschaltet: {string.Join(", ", interfaces.Select(i => known[i]))}" : "Verkehr je Gerät ausgeschaltet", new JsonArray(step), new JsonArray(apply), OpnCatalog.NetFlow.Key), null);
    }

    private static string? Clip(string? text) => text is { Length: > 500 } ? text[..500] : string.IsNullOrEmpty(text) ? null : text;
}
