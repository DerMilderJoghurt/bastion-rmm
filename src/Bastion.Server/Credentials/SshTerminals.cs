using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Remote;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Bastion.Server.Credentials;

/// <param name="Host">Ziel hinter dem Gerät, null = das Gerät selbst.</param>
/// <param name="Shown">Adresse für die Anzeige.</param>
/// <param name="Scope">Auftrag an den Agent, wenn weitere Netze im Spiel sind.</param>
public sealed record SshTarget(AgentEntity Agent, string? Host, int Port, string Shown, string User, AccessSecrets Secrets, string? Scope);

/// <summary>
/// SSH im Browser (ab 0.113.0): Der Server meldet sich über den Agent mit dem gespeicherten Zugang an und reicht nur das Terminal weiter.
/// Kennwort und Schlüssel kommen nie im Browser an. Gesprochen wird dort dasselbe Protokoll wie bei der Remote-Shell.
/// </summary>
public sealed class SshTerminals(RemoteSessionStore sessions, IHubContext<AgentHub, IAgentHubClient> hub, IServiceScopeFactory scopes, ILogger<SshTerminals> logger)
{
    /// <summary>Server → Browser: Der Server zeigt einen anderen Schlüssel, JSON mit known und seen.</summary>
    public const byte HostKey = 0x75;

    public RemoteSession Start(SshTarget target, Guid user, string userName)
    {
        var session = sessions.Create(target.Agent.Id, userName, user, kind: RemoteSession.SshKind, deviceName: target.Agent.Hostname, option: target.Host ?? "");
        session.TryClaimAgent();
        var (relay, own) = MemorySocket.Pair();
        session.Agent.TrySetResult(relay);
        _ = RelayEndpoints.RunAsync(session, relay, session.Viewer.Task, "SSH", sessions, scopes, logger);
        _ = Task.Run(async () =>
        {
            try { await new Terminal(this, target, session, own, userName).RunAsync(); }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException) { }
            catch (Exception ex) { logger.LogError(ex, "SSH-Sitzung {Session} ist abgebrochen", session.Id); }
            finally { sessions.Remove(session); own.Dispose(); }
        });
        return session;
    }

    private Task<NetTunnel> TunnelAsync(SshTarget t, string user, CancellationToken ct) => NetTunnel.OpenAsync(sessions, hub, t.Agent, user, ConnectModes.Ssh, t.Port, t.Host, t.Scope, ct);

    /// <summary>Ein einziger Versuch, ohne Terminal.</summary>
    /// <returns>Warum nicht, null = angemeldet.</returns>
    public async Task<string?> TestAsync(SshTarget target, string userName, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            var found = await SshLogin.ConnectAsync(() => TunnelAsync(target, userName, limit.Token), target.User, target.Secrets, await KnownKeyAsync(target, ct), null, limit.Token);
            found.Client.Dispose();
            await RememberAsync(target, found.HostKey, ct);
            return null;
        }
        catch (TunnelException ex) { return ex.Message; }
        catch (HostKeyException ex) { return ex.Message + " Öffne die Verbindung einmal, dort kannst du ihn ansehen und annehmen."; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return "SSH antwortet nicht rechtzeitig."; }
    }

    private async Task<string?> KnownKeyAsync(SshTarget t, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var host = t.Host ?? "";
        return await scope.ServiceProvider.GetRequiredService<BastionDbContext>().SshHostKeys.Where(k => k.AgentId == t.Agent.Id && k.Host == host && k.Port == t.Port).Select(k => k.Fingerprint).FirstOrDefaultAsync(ct);
    }

    private async Task RememberAsync(SshTarget t, string key, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await RememberAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), t.Agent.Id, t.Host ?? "", t.Port, key, ct);
    }

    /// <summary>Merkt sich den Schlüssel eines Servers oder ersetzt ihn.</summary>
    public static Task RememberAsync(BastionDbContext db, Guid agent, string host, int port, string key, CancellationToken ct)
        => db.Database.ExecuteSqlAsync($"INSERT INTO ssh_host_keys (agent_id, host, port, fingerprint, seen_utc) VALUES ({agent}, {host}, {port}, {key}, {DateTimeOffset.UtcNow}) ON CONFLICT (agent_id, host, port) DO UPDATE SET fingerprint = excluded.fingerprint, seen_utc = excluded.seen_utc", ct);

    private sealed class Terminal(SshTerminals owner, SshTarget target, RemoteSession session, WebSocket socket, string userName)
    {
        private readonly CancellationToken _ct = session.Ended.Token;
        private readonly Channel<byte[]> _typed = Channel.CreateUnbounded<byte[]>();
        private readonly SemaphoreSlim _restart = new(0);
        private uint _columns = 80, _rows = 24;
        private ShellStream? _shell;
        private volatile bool _ready, _waiting;

        public async Task RunAsync()
        {
            // Erst wenn das Fenster offen ist und seine Größe kennt. Sonst liefe eine Anmeldung, die niemand sieht.
            await session.Viewer.Task.WaitAsync(RemoteSessionStore.PairingTimeout, _ct);
            var sized = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reading = ReadAsync(sized);
            await Task.WhenAny(sized.Task, Task.Delay(TimeSpan.FromSeconds(5), _ct));
            var known = await owner.KnownKeyAsync(target, _ct);
            while (!reading.IsCompleted)
            {
                await OnceAsync(known);
                _ready = false;
                _waiting = true;
                await Task.WhenAny(_restart.WaitAsync(_ct), reading);
                _waiting = false;
                while (_restart.CurrentCount > 0) await _restart.WaitAsync(_ct);
                known = await owner.KnownKeyAsync(target, _ct); // vielleicht hat ihn der Benutzer gerade angenommen
            }
        }

        private async Task OnceAsync(string? known)
        {
            await SayAsync($"Melde an {target.Shown} als {target.User} an …", 36);
            SshClient? client = null;
            try
            {
                var secrets = target.Secrets;
                if (secrets.Password is null && secrets.Key is null) secrets = new(Password: await AskAsync(Texts.Say("Kennwort:") + " ", false));
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_ct);
                limit.CancelAfter(TimeSpan.FromMinutes(3));
                var found = await SshLogin.ConnectAsync(() => owner.TunnelAsync(target, userName, limit.Token), target.User, secrets, known, (text, visible) => AskAsync(text, visible).GetAwaiter().GetResult(), limit.Token);
                client = found.Client;
                if (known is null) await owner.RememberAsync(target, found.HostKey, _ct);
                using var shell = client.CreateShellStream("xterm-256color", _columns, _rows, 0, 0, 64 * 1024);
                _shell = shell;
                _ready = true;
                await SendAsync(RemoteShellProtocol.Info, Encoding.UTF8.GetBytes($"{target.User}@{target.Shown}{(target.Port == 22 ? "" : ":" + target.Port)}"));
                using var over = CancellationTokenSource.CreateLinkedTokenSource(_ct);
                await Task.WhenAny(OutputAsync(shell), InputAsync(shell, over));
                await over.CancelAsync();
                _shell = null;
                await SendAsync(RemoteShellProtocol.Exited, new byte[4]);
            }
            catch (TunnelException ex) { await FailedAsync(ex.Message); }
            catch (HostKeyException ex)
            {
                await FailedAsync(ex.Message);
                await SendAsync(HostKey, JsonSerializer.SerializeToUtf8Bytes(new { known = ex.Known, seen = ex.Seen }));
            }
            catch (OperationCanceledException) when (!_ct.IsCancellationRequested) { await FailedAsync("SSH antwortet nicht rechtzeitig."); }
            catch (SshException) { await FailedAsync("Die SSH-Verbindung ist abgerissen."); }
            finally
            {
                _shell = null;
                // Dispose wartet auf den Server, das hält hier niemanden auf.
                if (client is not null) _ = Task.Run(() => { try { client.Dispose(); } catch (Exception ex) when (ex is SshException or ObjectDisposedException or IOException) { } }, CancellationToken.None);
            }
        }

        private Task FailedAsync(string message) => SayAsync(message, 31, "\r\n" + Texts.Say("Enter drücken, um es noch einmal zu versuchen."));

        private Task SayAsync(string text, int color, string more = "") => SendAsync(RemoteShellProtocol.Stdout, Encoding.UTF8.GetBytes($"\e[{color}m{Plain(Texts.Say(text))}{more}\e[0m\r\n"));

        /// <summary>Texte des Servers dürfen das Terminal nicht umstellen.</summary>
        private static string Plain(string text) => new([.. text.Where(c => c >= ' ' && c != '\x7f')]);

        private Task SendAsync(byte type, ReadOnlyMemory<byte> body) => socket.SendAsync((byte[])[type, .. body.Span], WebSocketMessageType.Binary, true, _ct);

        private async Task ReadAsync(TaskCompletionSource sized)
        {
            var buffer = new byte[256 * 1024];
            while (true)
            {
                var length = 0;
                ValueWebSocketReceiveResult part;
                do
                {
                    part = await socket.ReceiveAsync(buffer.AsMemory(length), _ct);
                    if (part.MessageType == WebSocketMessageType.Close) { _typed.Writer.TryComplete(); return; }
                    if ((length += part.Count) == buffer.Length && !part.EndOfMessage) return;
                } while (!part.EndOfMessage);
                if (length == 0) continue;
                switch (buffer[0])
                {
                    case RemoteShellProtocol.Input when _waiting: if (buffer.AsSpan(1, length - 1).Contains((byte)'\r')) _restart.Release(); break;
                    case RemoteShellProtocol.Input: _typed.Writer.TryWrite(buffer[1..length]); break;
                    case RemoteShellProtocol.Restart when !_ready: _restart.Release(); break;
                    case RemoteShellProtocol.Restart: _shell?.Close(); _restart.Release(); break;
                    case RemoteShellProtocol.Resize when length == 5:
                        (_columns, _rows) = (Math.Clamp(BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(1)), (ushort)2, (ushort)1000), Math.Clamp(BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(3)), (ushort)2, (ushort)1000));
                        sized.TrySetResult();
                        try { _shell?.ChangeWindowSize(_columns, _rows, 0, 0); } catch (Exception ex) when (ex is SshException or ObjectDisposedException or InvalidOperationException) { }
                        break;
                }
            }
        }

        private async Task OutputAsync(ShellStream shell)
        {
            // Read wartet, bis etwas da ist, und braucht deshalb einen eigenen Faden.
            var chunks = Channel.CreateBounded<byte[]>(16);
            var reader = Task.Factory.StartNew(() =>
            {
                var buffer = new byte[32 * 1024];
                try { while (shell.Read(buffer, 0, buffer.Length) is > 0 and var n) chunks.Writer.WriteAsync(buffer[..n], _ct).AsTask().GetAwaiter().GetResult(); }
                catch (Exception ex) when (ex is SshException or ObjectDisposedException or IOException or OperationCanceledException or ChannelClosedException) { }
                finally { chunks.Writer.TryComplete(); }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            await foreach (var chunk in chunks.Reader.ReadAllAsync(_ct)) await SendAsync(RemoteShellProtocol.Stdout, chunk);
            await reader;
        }

        private async Task InputAsync(ShellStream shell, CancellationTokenSource over)
        {
            shell.Closed += (_, _) => { try { over.Cancel(); } catch (ObjectDisposedException) { } };
            try
            {
                await foreach (var data in _typed.Reader.ReadAllAsync(over.Token)) { shell.Write(data, 0, data.Length); shell.Flush(); }
            }
            catch (OperationCanceledException) when (!_ct.IsCancellationRequested) { await Task.Delay(TimeSpan.FromSeconds(5), _ct); } // der Rest der Ausgabe soll noch ankommen
            catch (Exception ex) when (ex is SshException or ObjectDisposedException or IOException) { }
        }

        /// <summary>Fragt im Terminal nach etwas. Verdecktes bleibt unsichtbar.</summary>
        private async Task<string> AskAsync(string text, bool visible)
        {
            await SendAsync(RemoteShellProtocol.Stdout, Encoding.UTF8.GetBytes(new string([.. text.Where(c => c >= ' ' || c is '\n')]).Replace("\n", "\r\n", StringComparison.Ordinal)));
            var line = new StringBuilder();
            await foreach (var data in _typed.Reader.ReadAllAsync(_ct))
                foreach (var c in Encoding.UTF8.GetString(data))
                    switch (c)
                    {
                        case '\r' or '\n': await SendAsync(RemoteShellProtocol.Stdout, "\r\n"u8.ToArray()); return line.ToString();
                        case '\x03': throw new TunnelException("Abgebrochen.");
                        case '\x7f' or '\b': if (line.Length > 0) { line.Length--; if (visible) await SendAsync(RemoteShellProtocol.Stdout, "\b \b"u8.ToArray()); } break;
                        case >= ' ' when line.Length < 512: line.Append(c); if (visible) await SendAsync(RemoteShellProtocol.Stdout, Encoding.UTF8.GetBytes(c.ToString())); break;
                    }
            throw new OperationCanceledException(_ct);
        }
    }
}
