using System.Diagnostics;
using Bastion.Agent.Services;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Updates;

/// <summary>
/// Probeverbindung (ab 0.57.0): Eine neue Version meldet sich neben der laufenden mit deren Zugangsdaten am Server an, ohne sie abzulösen.
/// Liest nur, ändert nichts am Gerät. Auch der Wächter prüft damit, ob der Server überhaupt erreichbar ist.
/// </summary>
public sealed class AgentTrial(IOptions<AgentOptions> options, AgentStateStore stateStore, ServerCertificateValidator certificates)
{
    public const string Command = "trial-connection";
    /// <summary>Steht vor dem Ergebnis, damit Log-Zeilen davor nicht stören.</summary>
    private const string Ok = "trial:ok", Error = "trial:error ";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(45);

    /// <summary>Sondermodus der neuen Programmdatei.</summary>
    public async Task<int> RunAsync()
    {
        var error = await ConnectAsync();
        Console.WriteLine(error is null ? Ok : Error + error.ReplaceLineEndings(" "));
        return error is null ? 0 : 1;
    }

    /// <summary>null, wenn die Verbindung steht und der Server der richtige ist, sonst der Grund.</summary>
    /// <param name="within">Wie lange der Server Zeit hat, sonst <see cref="Limit"/>.</param>
    public async Task<string?> ConnectAsync(TimeSpan? within = null)
    {
        try
        {
            var state = stateStore.Load() ?? throw new InvalidOperationException("Keine Zugangsdaten gefunden.");
            if (!Uri.TryCreate(state.ServerUrl, UriKind.Absolute, out var server)
                || server.Scheme != Uri.UriSchemeHttps && !(server.Scheme == Uri.UriSchemeHttp && options.Value.AllowInsecureHttp))
                throw new InvalidOperationException("Ungültige Server-Adresse.");
            using var limit = new CancellationTokenSource(within ?? Limit);
            await using var connection = new HubConnectionBuilder().WithUrl(new Uri(server, AgentProtocol.TrialHubPath), o =>
            {
                o.Headers[AgentProtocol.AgentIdHeader] = state.AgentId.ToString();
                o.Headers[AgentProtocol.AgentSecretHeader] = state.AgentSecret;
                o.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.WebSockets;
                o.SkipNegotiation = true;
                o.WebSocketConfiguration = ws => ws.RemoteCertificateValidationCallback = certificates.Callback;
            }).Build();
            await connection.StartAsync(limit.Token);
            var key = await connection.InvokeAsync<string>(nameof(IAgentTrialHubServer.Check), InventoryCollector.AgentVersion, limit.Token);
            return state.UpdatePublicKey is null || key == state.UpdatePublicKey ? null : "Der Server meldet einen anderen Update-Schlüssel als gemerkt.";
        }
        catch (OperationCanceledException) { return "Der Server hat nicht rechtzeitig geantwortet."; }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Startet die neue Programmdatei im Probemodus, während diese hier weiterläuft.</summary>
    public static async Task<string?> RunOtherAsync(string exe, CancellationToken ct)
    {
        using var process = Process.Start(new ProcessStartInfo(exe, [Command, .. Environment.GetCommandLineArgs().Skip(1)])
        {
            UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true,
        }) ?? throw new InvalidOperationException("Neue Programmdatei startet nicht.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Limit + TimeSpan.FromSeconds(45));
        try
        {
            var output = await process.StandardOutput.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token);
            return Result(output, process.ExitCode);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return "Die Probeverbindung hat zu lange gedauert."; }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        }
    }

    internal static string? Result(string output, int exitCode)
    {
        var line = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("trial:", StringComparison.Ordinal));
        if (line == Ok && exitCode == 0) return null;
        return line?.StartsWith(Error, StringComparison.Ordinal) == true ? line[Error.Length..] : $"Die neue Version ist beim Testen abgestürzt (Code {exitCode}).";
    }
}
