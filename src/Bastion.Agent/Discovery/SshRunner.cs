using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bastion.Agent.Services;
using Bastion.Shared.Contracts;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Bastion.Agent.Discovery;

/// <summary>Meldet sich per SSH an einem Gerät ohne Agent an, führt Befehle aus und überträgt Dateien (ab 0.87.0). Was die Ausgaben bedeuten, weiß nur der Server.</summary>
public sealed class SshRunner(AgentStateStore store, ServerCertificateValidator certificates, ILogger<SshRunner> logger)
{
    private const int Parallel = 8;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);
    /// <summary>Kürzer als die Wartezeit des Servers, damit der den Grund erfährt.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(225);
    private readonly SemaphoreSlim _slots = new(Parallel);

    public async Task<AgentActionResult> RunAsync(IReadOnlyDictionary<string, string> args)
    {
        SshOrder? order;
        try { order = JsonSerializer.Deserialize<SshOrder>(args.GetValueOrDefault("order") ?? ""); }
        catch (JsonException) { order = null; }
        if (order is not { Host: not null, Access: { User.Length: > 0, Port: > 0 and <= 65535 }, Steps.Count: > 0 and <= SshSteps.MaxSteps } || order.Steps.Any(s => s is null || !Valid(s))) return new(false, "Ungültiger Auftrag.");
        using var limit = new CancellationTokenSource(Limit);
        SshAnswer answer;
        try
        {
            await _slots.WaitAsync(limit.Token);
            try { answer = await AnswerAsync(order, Files, limit.Token); }
            finally { _slots.Release(); }
        }
        catch (OperationCanceledException) { answer = Failed(SshStates.Failed, "Das Gerät antwortet zu langsam, die Abfrage wurde nicht fertig."); }
        // Weder Befehle noch Ausgaben, nur wie es ausging.
        logger.LogTrace("SSH: {State}, {Done} von {Count} Schritten", answer.State, answer.Results.Count, order.Steps.Count);
        return new(answer.State == SshStates.Ok, answer.Message, answer.Pack());
    }

    private static bool Valid(SshStep s) => s.Kind switch
    {
        SshSteps.Run => !string.IsNullOrEmpty(s.Text),
        SshSteps.Get => !string.IsNullOrEmpty(s.Text) && s.File is not null,
        SshSteps.Put => !string.IsNullOrEmpty(s.Text) && s.File is not null && s.Sha256 is { Length: 64 },
        _ => false,
    };

    private static SshAnswer Failed(string state, string message, string? ip = null, string? key = null, string? software = null) => new(state, message, ip, key, software, []);

    internal static async Task<SshAnswer> AnswerAsync(SshOrder order, Func<HttpClient> files, CancellationToken ct)
    {
        if (await NetworkDevices.ResolveAsync(order.Host, ct) is not { } ip) return Failed(SshStates.Unresolved, "Der Name lässt sich im Netz des überwachenden Geräts nicht auflösen.");
        var results = new List<SshStepResult>();
        string? seen = null, banner = null;
        ConnectionInfo info;
        try { info = Info(ip, order.Access); }
        catch (Exception ex) when (ex is SshException or InvalidOperationException or NotSupportedException or FormatException or ArgumentException or CryptographicException or IOException)
        {
            return Failed(SshStates.Key, ex is SshPassPhraseNullOrEmptyException ? "Der private Schlüssel ist mit einem Kennwort geschützt. Bitte trag es ein." : "Der private Schlüssel ist nicht lesbar oder sein Kennwort stimmt nicht.", ip.ToString());
        }
        SshAnswer Done(string state, string message) => new(state, message, ip.ToString(), seen, info.ServerVersion, results, banner);
        void Check(object? _, HostKeyEventArgs e) => e.CanTrust = (seen = Fingerprint(e.HostKey)) is var key && (order.Access.HostKey is not { Length: > 0 } known || known == key);
        try
        {
            using var client = new SshClient(info);
            client.HostKeyReceived += Check;
            using (var connecting = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                connecting.CancelAfter(ConnectTimeout);
                try { await client.ConnectAsync(connecting.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Done(SshStates.Unreachable, $"Port {order.Access.Port} antwortet nicht rechtzeitig."); }
            }
            SftpClient? sftp = null;
            SshTerminal? terminal = null;
            try
            {
                if (order.Terminal)
                {
                    terminal = new SshTerminal(client.CreateShellStream("vt100", SshTerminal.Columns, SshTerminal.Rows, 0, 0, 65536));
                    banner = await terminal.OpenAsync(order.Access, ct);
                }
                var left = SshSteps.MaxTotal;
                foreach (var step in order.Steps)
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    limit.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(step.Seconds, 1, SshSteps.MaxSeconds)));
                    var max = Math.Min(Math.Clamp(step.MaxBytes, 1, SshSteps.MaxBytes), left);
                    SshStepResult result;
                    try
                    {
                        if (step.Kind == SshSteps.Run) result = terminal is not null ? await terminal.RunAsync(step.Text, max, limit.Token) : await RunAsync(client, step.Text, max, limit.Token);
                        else
                        {
                            if (sftp is null)
                            {
                                sftp = new SftpClient(Info(ip, order.Access));
                                sftp.HostKeyReceived += Check;
                                await sftp.ConnectAsync(limit.Token);
                            }
                            result = step.Kind == SshSteps.Get ? await GetAsync(sftp, step, files, limit.Token) : await PutAsync(sftp, step, files, limit.Token);
                        }
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { result = new("", Error: Slow(step.Seconds)); }
                    catch (Exception ex) when (ex is SshConnectionException or SocketException or ObjectDisposedException || ex is SshException && !client.IsConnected) { result = new("", Error: Dropped); }
                    var gone = !client.IsConnected || terminal is { Closed: true };
                    if (step.MayDrop && (gone || limit.IsCancellationRequested)) result = result with { Error = null };
                    results.Add(result);
                    left -= Encoding.UTF8.GetByteCount(result.Output);
                    if (step.MayDrop && gone) break;
                    if (gone && results.Count < order.Steps.Count) return Done(SshStates.Failed, Dropped);
                    if (left <= 0) return Done(SshStates.Failed, "Das Gerät hat zu viel auf einmal geantwortet.");
                }
            }
            finally { terminal?.Dispose(); sftp?.Dispose(); }
            return Done(SshStates.Ok, "");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Der Schlüssel steht fest, bevor sich jemand anmeldet. Passt er nicht, kommt nur ein allgemeiner Fehler.
            if (seen is not null && order.Access.HostKey is { Length: > 0 } known && seen != known) return Done(SshStates.HostKey, "Das Gerät zeigt einen anderen SSH-Schlüssel als bisher. Bastion hat sich nicht angemeldet.");
            return ex switch
            {
                SshAuthenticationException => Done(SshStates.Login, order.Access.PrivateKey is null ? "Benutzer oder Kennwort stimmt nicht." : "Das Gerät nimmt weder den Schlüssel noch das Kennwort an."),
                SshOperationTimeoutException => Done(SshStates.Unreachable, "Das Gerät hat beim Verbinden nicht rechtzeitig geantwortet."),
                SshConnectionException { DisconnectReason: Renci.SshNet.Messages.Transport.DisconnectReason.KeyExchangeFailed } when seen is null => order.Access.HostKey is { Length: > 0 } && ex.Message.Contains("host key", StringComparison.OrdinalIgnoreCase)
                    ? Done(SshStates.HostKey, "Das Gerät bietet den bekannten SSH-Schlüssel nicht mehr an. Bastion hat sich nicht angemeldet.")
                    : Done(SshStates.Methods, order.Access.OldMethods ? "Das Gerät bietet kein Verfahren an, das Bastion kennt." : "Das Gerät bietet nur Verfahren an, die als unsicher gelten. Schalte „Alte Verfahren zulassen“ ein, wenn es nichts Besseres kann."),
                SocketException { SocketErrorCode: SocketError.ConnectionRefused } => Done(SshStates.Unreachable, $"An Port {order.Access.Port} nimmt das Gerät keine Verbindung an. Ist SSH dort eingeschaltet?"),
                SocketException => Done(SshStates.Unreachable, "Das Gerät ist über SSH nicht erreichbar."),
                SshConnectionException or ProxyException => Done(SshStates.Unreachable, "Das Gerät hat die Verbindung beim Anmelden beendet."),
                _ => Done(SshStates.Failed, $"SSH ist gescheitert ({ex.GetType().Name})."),
            };
        }
    }

    internal const string Dropped = "Die Verbindung ist abgerissen.";
    internal static string Slow(int seconds) => $"Nach {Math.Clamp(seconds, 1, SshSteps.MaxSeconds)} Sekunden abgebrochen.";

    /// <summary>„Art SHA256:Fingerabdruck“, wie es auch OpenSSH zeigt.</summary>
    internal static string Fingerprint(byte[] key)
    {
        var length = key.Length < 4 ? 0 : BinaryPrimitives.ReadInt32BigEndian(key);
        var type = length > 0 && length <= Math.Min(64, key.Length - 4) ? Encoding.ASCII.GetString(key, 4, length) : "unbekannt";
        return $"{type} SHA256:{Convert.ToBase64String(SHA256.HashData(key)).TrimEnd('=')}";
    }

    private static readonly HashSet<string> OldKeyExchanges = ["diffie-hellman-group1-sha1", "diffie-hellman-group14-sha1", "diffie-hellman-group-exchange-sha1"], OldHostKeys = ["ssh-rsa", "ssh-dss"];
    private static bool OldCipher(string name) => name.EndsWith("-cbc", StringComparison.Ordinal) || name.StartsWith("arcfour", StringComparison.Ordinal);
    private static bool OldMac(string name) => name.StartsWith("hmac-md5", StringComparison.Ordinal) || name.StartsWith("hmac-sha1-96", StringComparison.Ordinal);

    private static ConnectionInfo Info(IPAddress ip, SshAccess access)
    {
        var methods = new List<AuthenticationMethod>();
        if (access.PrivateKey is { Length: > 0 } key)
        {
            using var text = new MemoryStream(Encoding.UTF8.GetBytes(key.ReplaceLineEndings("\n").Trim() + "\n"));
            methods.Add(new PrivateKeyAuthenticationMethod(access.User, string.IsNullOrEmpty(access.Passphrase) ? new PrivateKeyFile(text) : new PrivateKeyFile(text, access.Passphrase)));
        }
        if (access.Password is { Length: > 0 } password || methods.Count == 0)
        {
            password = access.Password ?? "";
            methods.Add(new PasswordAuthenticationMethod(access.User, password));
            // Viele Geräte fragen das Kennwort nur so ab. Beantwortet wird, was verdeckt eingegeben würde.
            var asked = new KeyboardInteractiveAuthenticationMethod(access.User);
            asked.AuthenticationPrompt += (_, e) => { foreach (var p in e.Prompts) p.Response = p.IsEchoed ? "" : password; };
            methods.Add(asked);
        }
        var info = new ConnectionInfo(ip.ToString(), access.Port, access.User, [.. methods]) { Timeout = ConnectTimeout, Encoding = Encoding.UTF8, RetryAttempts = 1 };
        // Mit bekanntem Schlüssel nur dessen Art aushandeln: Ein Gerät hat mehrere, und jeder hat einen anderen Fingerabdruck.
        var type = access.HostKey?.Split(' ')[0];
        Keep(info.HostKeyAlgorithms, n => (access.OldMethods || !OldHostKeys.Contains(n)) && (string.IsNullOrEmpty(type) || n == type || type == "ssh-rsa" && n.StartsWith("rsa-sha2-", StringComparison.Ordinal)));
        if (access.OldMethods) return info;
        Keep(info.KeyExchangeAlgorithms, n => !OldKeyExchanges.Contains(n));
        Keep(info.Encryptions, n => !OldCipher(n));
        Keep(info.HmacAlgorithms, n => !OldMac(n));
        return info;
    }

    private static void Keep<T>(IDictionary<string, T> list, Func<string, bool> keep) { foreach (var name in list.Keys.Where(n => !keep(n)).ToList()) list.Remove(name); }

    // ---- Befehle ----
    private static async Task<SshStepResult> RunAsync(SshClient client, string text, int max, CancellationToken ct)
    {
        using var command = client.CreateCommand(text);
        var (output, errors) = (new LimitedText(max), new LimitedText(4096));
        var running = command.ExecuteAsync(ct);
        var reading = Task.WhenAll(output.ReadAsync(command.OutputStream), errors.ReadAsync(command.ExtendedOutputStream));
        var slow = false;
        try { await running; }
        catch (OperationCanceledException) { slow = true; }
        // Der Rest liegt schon bereit. Bricht der Befehl ab, endet der Strom nicht immer von selbst.
        try { await reading.WaitAsync(TimeSpan.FromSeconds(slow ? 1 : 10), CancellationToken.None); }
        catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException) { }
        if (slow) return output.Result() with { Error = "Der Befehl wurde nicht rechtzeitig fertig." };
        var result = output.Result() with { Exit = command.ExitStatus };
        return result.Exit is null or 0 || errors.Result().Output.Trim() is not { Length: > 0 } why ? result : result with { Error = why.Length > 500 ? why[..500] : why };
    }

    /// <summary>Sammelt höchstens so viele Bytes und liest den Rest weg, sonst bliebe der Befehl stehen.</summary>
    private sealed class LimitedText(int max)
    {
        private readonly MemoryStream _bytes = new();
        private bool _cut;
        public async Task ReadAsync(Stream source)
        {
            var buffer = new byte[16384];
            int n;
            while ((n = await source.ReadAsync(buffer)) > 0)
                lock (_bytes)
                {
                    var take = (int)Math.Min(n, max - _bytes.Length);
                    _bytes.Write(buffer, 0, take);
                    _cut |= take < n;
                }
        }
        public SshStepResult Result() { lock (_bytes) return new(Encoding.UTF8.GetString(_bytes.GetBuffer(), 0, (int)_bytes.Length).Replace("\0", ""), Truncated: _cut); }
    }

    // ---- Dateien ----
    private HttpClient Files()
    {
        var state = store.Load() ?? throw new InvalidOperationException("Der Agent ist nicht angemeldet.");
        var http = new HttpClient(certificates.CreateHandler()) { BaseAddress = new Uri(state.ServerUrl), Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.Add(AgentProtocol.AgentIdHeader, state.AgentId.ToString());
        http.DefaultRequestHeaders.Add(AgentProtocol.AgentSecretHeader, state.AgentSecret);
        return http;
    }

    private const string ServerFailed = "Die Datei ließ sich nicht mit dem Bastion-Server austauschen.", TooBig = "Die Datei ist zu groß.";

    private static async Task<SshStepResult> GetAsync(SftpClient sftp, SshStep step, Func<HttpClient> files, CancellationToken ct)
    {
        try
        {
            await using var source = await sftp.OpenAsync(step.Text, FileMode.Open, FileAccess.Read, ct);
            await using var counted = new HashingStream(source, SshSteps.MaxFile);
            using var http = files();
            using var content = new StreamContent(counted);
            using var answer = await http.PostAsync(SshSteps.FilePath + step.File, content, ct);
            return !answer.IsSuccessStatusCode ? new("", Error: ServerFailed) : new("", Sha256: counted.Hash(), Size: counted.Count);
        }
        catch (Exception ex) when (Find(ex) is { } why) { return new("", Error: why); }
    }

    private static async Task<SshStepResult> PutAsync(SftpClient sftp, SshStep step, Func<HttpClient> files, CancellationToken ct)
    {
        try
        {
            using var http = files();
            using var answer = await http.GetAsync(SshSteps.FilePath + step.File, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!answer.IsSuccessStatusCode) return new("", Error: ServerFailed);
            await using var counted = new HashingStream(await answer.Content.ReadAsStreamAsync(ct), SshSteps.MaxFile);
            await sftp.UploadFileAsync(counted, step.Text, ct);
            var hash = counted.Hash();
            if (hash.Equals(step.Sha256, StringComparison.OrdinalIgnoreCase)) return new("", Sha256: hash, Size: counted.Count);
            await sftp.DeleteFileAsync(step.Text, ct);
            return new("", Error: "Die Prüfsumme der Datei stimmt nicht.");
        }
        catch (Exception ex) when (Find(ex) is { } why) { return new("", Error: why); }
    }

    private static string? Find(Exception ex) => ex switch
    {
        SftpPathNotFoundException => "Diese Datei oder ihren Ordner gibt es am Gerät nicht.",
        SftpPermissionDeniedException => "Dem Benutzer fehlt am Gerät das Recht für diese Datei.",
        InvalidDataException or HttpRequestException { InnerException: InvalidDataException } => TooBig,
        HttpRequestException or InvalidOperationException => ServerFailed,
        SftpException => "Das Gerät hat die Datei abgelehnt.",
        _ => null,
    };

    /// <summary>Rechnet beim Lesen die Prüfsumme mit und hört auf, wenn es zu viel wird.</summary>
    private sealed class HashingStream(Stream inner, long max) : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public long Count { get; private set; }
        public string Hash() => Convert.ToHexStringLower(_hash.GetHashAndReset());
        private int Took(ReadOnlySpan<byte> part)
        {
            _hash.AppendData(part);
            if ((Count += part.Length) > max) throw new InvalidDataException(TooBig);
            return part.Length;
        }
        public override int Read(byte[] buffer, int offset, int count) => Took(buffer.AsSpan(offset, inner.Read(buffer, offset, count)));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) { var n = await inner.ReadAsync(buffer, ct); return Took(buffer.Span[..n]); }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) { _hash.Dispose(); inner.Dispose(); } base.Dispose(disposing); }
    }
}
