using System.Diagnostics;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bastion.Agent.Channels;

/// <summary>
/// VM-Konsole für Proxmox-VMs (QEMU, ab 0.22.0): Der Agent lässt Proxmox per „pvesh create …/vncproxy“ einen
/// VNC-Port für die VM öffnen, verbindet sich lokal damit und reicht den RFB-Strom unverändert durch.
/// Der Browser (noVNC) bekommt als erste Nachricht das Einmal-Kennwort als JSON-Text.
/// </summary>
public sealed partial class ConsoleChannel(ChannelSocket socket, string? option, ILogger<ConsoleChannel> logger)
{
    [GeneratedRegex(@"^([A-Za-z0-9][A-Za-z0-9.\-]{0,62}):(\d{1,9})$")] private static partial Regex OptionPattern();

    private const string Pvesh = "/usr/bin/pvesh";

    private sealed record VncProxy(int Port, string? Ticket, string? Password);

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var m = OptionPattern().Match(option ?? "");
        if (!m.Success || !File.Exists(Pvesh)) { await FailAsync("Ungültige VM oder kein Proxmox-Host.", session.Token); return; }
        var (node, vmid) = (m.Groups[1].Value, m.Groups[2].Value);

        var (code, output, error) = await RunAsync(["create", $"/nodes/{node}/qemu/{vmid}/vncproxy", "--generate-password", "1", "--output-format", "json"]);
        VncProxy? proxy = null;
        if (code == 0)
        {
            try { proxy = JsonSerializer.Deserialize<VncProxy>(output, JsonSerializerOptions.Web); }
            catch (JsonException) { }
        }
        if (proxy is null || proxy.Port is <= 0 or > 65535)
        {
            await FailAsync(error.Length > 0 ? error : "Proxmox hat keinen VNC-Zugang geöffnet (läuft die VM?).", session.Token);
            return;
        }

        // vncproxy wartet nur wenige Sekunden auf die Verbindung.
        using var tcp = new TcpClient { NoDelay = true };
        for (var attempt = 0; ; attempt++)
        {
            try { await tcp.ConnectAsync("127.0.0.1", proxy.Port, session.Token); break; }
            catch (SocketException) when (attempt < 20) { await Task.Delay(250, session.Token); }
            catch (SocketException ex) { await FailAsync("Der VNC-Port der VM ist nicht erreichbar: " + ex.Message, session.Token); return; }
        }
        logger.LogInformation("VM-Konsole für {Node}/{VmId} auf Port {Port} geöffnet", node, vmid, proxy.Port);

        var hello = JsonSerializer.SerializeToUtf8Bytes(new { password = proxy.Password ?? proxy.Ticket ?? "", vmid }, JsonSerializerOptions.Web);
        await socket.SendRawAsync(hello, WebSocketMessageType.Text, session.Token);

        var stream = tcp.GetStream();
        var toBrowser = Task.Run(async () =>
        {
            var buffer = new byte[64 * 1024];
            while (!session.IsCancellationRequested)
            {
                var n = await stream.ReadAsync(buffer, session.Token);
                if (n == 0) break;
                await socket.SendRawAsync(buffer.AsMemory(0, n), WebSocketMessageType.Binary, session.Token);
            }
        }, session.Token);
        var toVm = Task.Run(async () =>
        {
            while (!session.IsCancellationRequested)
            {
                var msg = await socket.ReceiveAsync(1024 * 1024, session.Token);
                if (msg is null) break;
                await stream.WriteAsync(msg, session.Token);
            }
        }, session.Token);
        try { await Task.WhenAny(toBrowser, toVm); }
        finally
        {
            await session.CancelAsync();
            try { await Task.WhenAll(toBrowser, toVm); } catch (Exception) { }
            logger.LogInformation("VM-Konsole für {Node}/{VmId} beendet", node, vmid);
        }
    }

    private Task FailAsync(string message, CancellationToken ct)
        => socket.SendRawAsync(JsonSerializer.SerializeToUtf8Bytes(new { error = message }, JsonSerializerOptions.Web), WebSocketMessageType.Text, ct);

    private static async Task<(int Code, string Output, string Error)> RunAsync(string[] args)
    {
        var psi = new ProcessStartInfo(Pvesh) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["LC_ALL"] = "C";
        using var p = Bastion.Agent.Actions.VerboseLog.Start(psi)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch (InvalidOperationException) { } return (-1, "", "pvesh hat nicht rechtzeitig geantwortet."); }
        return (p.ExitCode, await output, (await error).Trim());
    }
}
