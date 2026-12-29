using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Discovery;

/// <summary>Liest auf Knopfdruck alle SNMP-Werte eines Geräts (ab 0.78.0) und schickt sie in Teilen an den Server. Von selbst startet der Agent das nie.</summary>
public sealed class SnmpWalks(ILogger<SnmpWalks> logger)
{
    private const int PerPart = 500, Parallel = 4;
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(2);
    private readonly ConcurrentDictionary<Guid, (Guid Walk, CancellationTokenSource Stop)> _running = new();

    /// <summary>Schickt einen Teil. false = der Server kennt den Lauf nicht mehr, dann hört der Agent auf.</summary>
    public Func<SnmpWalkPart, Task<bool>>? Report { get; set; }

    public AgentActionResult Action(IReadOnlyDictionary<string, string> args)
    {
        SnmpWalkOrder? order;
        try { order = JsonSerializer.Deserialize<SnmpWalkOrder>(args.GetValueOrDefault("order") ?? "null"); }
        catch (JsonException) { order = null; }
        switch (args.GetValueOrDefault("op"))
        {
            case "stop" when Guid.TryParse(args.GetValueOrDefault("id"), out var id):
                foreach (var (_, run) in _running.Where(r => r.Value.Walk == id)) Cancel(run.Stop);
                return new(true, "Abgebrochen.");
            case "start" when order is { Host.Length: > 0, Access: not null }:
                if (_running.Count >= Parallel) return new(false, $"Dieses Gerät liest gerade schon {Parallel} andere aus. Bitte kurz warten.");
                var stop = new CancellationTokenSource(SnmpTypes.MaxDuration);
                if (!_running.TryAdd(order.Device, (order.Id, stop))) { stop.Dispose(); return new(false, "Das Gerät wird gerade schon ausgelesen."); }
                _ = Task.Run(() => RunAsync(order, stop));
                return new(true, "Die Werte werden gelesen.");
            default: return new(false, "Ungültiger Auftrag.");
        }
    }

    private static void Cancel(CancellationTokenSource stop)
    {
        try { stop.Cancel(); } catch (ObjectDisposedException) { }
    }

    private async Task RunAsync(SnmpWalkOrder order, CancellationTokenSource stop)
    {
        var watch = Stopwatch.StartNew();
        List<SnmpValueDto> part = [];
        var (count, known, sent) = (0, true, TimeSpan.Zero);
        async Task SendAsync(bool finished, bool limited = false, string? error = null)
        {
            if (Report is not { } report) throw new InvalidOperationException("Keine Verbindung zum Server.");
            known = await report(new(order.Id, order.Device, [.. part], finished, limited, error));
            part.Clear();
            sent = watch.Elapsed;
        }
        try
        {
            string? error = null;
            var limited = false;
            try
            {
                var ip = IPAddress.TryParse(order.Host, out var fixedIp) ? fixedIp : (await Dns.GetHostAddressesAsync(order.Host, AddressFamily.InterNetwork, stop.Token)).FirstOrDefault()
                    ?? throw new SnmpFailure("Der Name lässt sich im Netz des überwachenden Geräts nicht auflösen.");
                var client = new SnmpClient(new(ip, order.Access.Port), order.Access, order.TimeoutMs, order.Retries);
                var max = Math.Clamp(order.Max, 1, SnmpTypes.MaxCount);
                await foreach (var value in order.Roots is { Count: > 0 } roots ? client.WalkAsync(roots, stop.Token) : client.WalkAsync(order.Vendor, stop.Token))
                {
                    if (count == max) { limited = true; break; }
                    count++;
                    part.Add(value);
                    if (part.Count >= PerPart || watch.Elapsed - sent > Every) await SendAsync(false);
                    if (!known) { logger.LogInformation("SNMP-Werte von {Host}: vom Server abgebrochen", order.Host); return; }
                }
                if (count == 0 && order.Roots is not { Count: > 0 }) error = "Das Gerät liefert keine Werte. Darf der Benutzer oder die Community alles lesen?";
            }
            catch (SnmpFailure ex) { error = ex.Message; }
            catch (SocketException) { error = "Der Name lässt sich im Netz des überwachenden Geräts nicht auflösen."; }
            catch (OperationCanceledException) { error = watch.Elapsed >= SnmpTypes.MaxDuration - TimeSpan.FromSeconds(1) ? $"Nach {SnmpTypes.MaxDuration.TotalMinutes:0} Minuten beendet." : "Abgebrochen."; }
            await SendAsync(true, limited, error);
            logger.LogInformation("SNMP-Werte von {Host}: {Count} in {Seconds:0} s{Error}", order.Host, count, watch.Elapsed.TotalSeconds, error is null ? "" : ", " + error);
        }
        // Ohne Verbindung merkt der Server von selbst, dass nichts mehr kommt.
        catch (Exception ex) { logger.LogInformation("SNMP-Werte von {Host} nicht übertragen: {Message}", order.Host, ex.Message); }
        finally
        {
            _running.TryRemove(order.Device, out _);
            stop.Dispose();
        }
    }
}
