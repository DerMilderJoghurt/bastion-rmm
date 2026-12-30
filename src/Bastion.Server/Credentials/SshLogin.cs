using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Transport;
using ConnectionInfo = Renci.SshNet.ConnectionInfo;

namespace Bastion.Server.Credentials;

/// <summary>Der Server zeigt einen anderen Schlüssel als beim ersten Mal.</summary>
public sealed class HostKeyException(string known, string seen) : Exception("Der Server zeigt einen anderen Schlüssel als beim letzten Mal.")
{
    public string Known { get; } = known;
    public string Seen { get; } = seen;
}

/// <summary>Meldet sich mit einem Zugang per SSH an, über den Port eines <see cref="NetTunnel"/>.</summary>
public static class SshLogin
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    /// <param name="Client">Angemeldete Verbindung.</param>
    /// <param name="HostKey">Art und Fingerabdruck des Servers.</param>
    public sealed record Session(SshClient Client, string HostKey);

    /// <param name="tunnel">Öffnet einen Tunnel. Wird ein zweites Mal gebraucht, wenn der Server das Kennwort nur als Frage annimmt.</param>
    /// <param name="ask">Fragt den Benutzer nach etwas, das der Zugang nicht beantwortet (Text, sichtbar?), zum Beispiel nach einem Einmalcode.</param>
    /// <exception cref="TunnelException">Mit einer Meldung für den Benutzer.</exception>
    public static async Task<Session> ConnectAsync(Func<Task<NetTunnel>> tunnel, string user, AccessSecrets secrets, string? knownKey, Func<string, bool, string>? ask, CancellationToken ct)
    {
        List<AuthenticationMethod> methods = [];
        if (secrets.Key is { } key) methods.Add(new PrivateKeyAuthenticationMethod(user, ReadKey(key, secrets.Passphrase)));
        if (secrets.Password is { } password) methods.Add(new PasswordAuthenticationMethod(user, password));
        try
        {
            if (methods.Count > 0) return await TryAsync(await tunnel(), user, methods, knownKey, ct);
        }
        // So bleibt es bei einem Versuch mit dem Kennwort: Erst wenn der Server diesen Weg gar nicht anbietet, kommt der andere dran.
        catch (SshAuthenticationException ex) when (ex.Message.StartsWith("No suitable", StringComparison.Ordinal) && (secrets.Password is not null || ask is not null)) { }
        catch (SshAuthenticationException) { throw new TunnelException(secrets.Key is null ? "Benutzer oder Kennwort stimmen nicht." : "Der Server hat den Schlüssel oder das Kennwort nicht angenommen."); }

        var asked = new KeyboardInteractiveAuthenticationMethod(user);
        var told = false;
        asked.AuthenticationPrompt += (_, e) =>
        {
            foreach (var p in e.Prompts)
                if (!told && !p.IsEchoed && secrets.Password is { } known) (p.Response, told) = (known, true);
                else p.Response = ask?.Invoke(p.Request, p.IsEchoed) ?? "";
        };
        try { return await TryAsync(await tunnel(), user, [asked], knownKey, ct); }
        catch (SshAuthenticationException ex)
        {
            throw new TunnelException(ex.Message.StartsWith("No suitable", StringComparison.Ordinal) ? secrets.Key is null ? "Der Server nimmt keine Anmeldung mit Kennwort an, er will einen Schlüssel." : "Der Server hat den Schlüssel nicht angenommen."
                : "Benutzer oder Kennwort stimmen nicht.");
        }
    }

    private static async Task<Session> TryAsync(NetTunnel tunnel, string user, List<AuthenticationMethod> methods, string? knownKey, CancellationToken ct)
    {
        string? seen = null;
        var info = new ConnectionInfo("127.0.0.1", tunnel.Port, user, [.. methods]) { Timeout = Limit, Encoding = Encoding.UTF8, RetryAttempts = 1 };
        // Mit bekanntem Schlüssel nur dessen Art aushandeln: Ein Server hat mehrere, und jeder hat einen anderen Fingerabdruck.
        if (knownKey?.Split(' ')[0] is { } type)
        {
            var names = info.HostKeyAlgorithms.Keys.Where(n => n == type || type == "ssh-rsa" && n.StartsWith("rsa-sha2-", StringComparison.Ordinal)).ToList();
            if (names.Count > 0) foreach (var other in info.HostKeyAlgorithms.Keys.Except(names).ToList()) info.HostKeyAlgorithms.Remove(other);
        }
        var client = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
        client.HostKeyReceived += (_, e) => e.CanTrust = (seen = Fingerprint(e.HostKey)) is var now && (knownKey is null || knownKey == now);
        try
        {
            await client.ConnectAsync(ct);
            return new(client, seen!);
        }
        catch (Exception ex)
        {
            client.Dispose();
            await tunnel.DisposeAsync();
            if (seen is not null && knownKey is not null && seen != knownKey) throw new HostKeyException(knownKey, seen);
            // Hat der Server nur noch Schlüssel anderer Art, scheitert schon das Aushandeln.
            if (knownKey is not null && ex is SshConnectionException { DisconnectReason: DisconnectReason.KeyExchangeFailed }) throw new HostKeyException(knownKey, "");
            throw ex switch
            {
                SshAuthenticationException or OperationCanceledException => ex,
                SshOperationTimeoutException => new TunnelException("SSH antwortet nicht rechtzeitig."),
                SshConnectionException { DisconnectReason: DisconnectReason.KeyExchangeFailed } => new TunnelException("Der Server kann nur veraltete Verschlüsselung. Damit verbindet sich Bastion nicht."),
                SshException or SocketException or IOException or ObjectDisposedException => new TunnelException("SSH hat die Verbindung beendet, bevor die Anmeldung fertig war."),
                _ => ex,
            };
        }
    }

    /// <summary>Liest einen privaten Schlüssel (OpenSSH, PEM, PuTTY).</summary>
    /// <exception cref="TunnelException">Mit dem Grund, wenn er sich nicht lesen lässt.</exception>
    public static PrivateKeyFile ReadKey(string key, string? passphrase)
    {
        try
        {
            using var text = new MemoryStream(Encoding.UTF8.GetBytes(key.ReplaceLineEndings("\n").Trim() + "\n"));
            return string.IsNullOrEmpty(passphrase) ? new(text) : new(text, passphrase);
        }
        catch (SshPassPhraseNullOrEmptyException) { throw new TunnelException("Der Schlüssel ist mit einem Kennwort geschützt. Bitte trag es ein."); }
        catch (Exception ex) when (ex is SshException or InvalidOperationException or NotSupportedException or FormatException or ArgumentException or CryptographicException or IOException or IndexOutOfRangeException or OverflowException)
        {
            throw new TunnelException(string.IsNullOrEmpty(passphrase) ? "Der Schlüssel lässt sich nicht lesen. Füge den ganzen privaten Schlüssel ein, mit der ersten und der letzten Zeile." : "Der Schlüssel lässt sich nicht lesen, oder sein Kennwort stimmt nicht.");
        }
    }

    internal static string Fingerprint(byte[] key)
    {
        var length = key.Length < 4 ? 0 : BinaryPrimitives.ReadInt32BigEndian(key);
        var type = length > 0 && length <= Math.Min(64, key.Length - 4) ? Encoding.ASCII.GetString(key, 4, length) : "unbekannt";
        return $"{type} SHA256:{Convert.ToBase64String(SHA256.HashData(key)).TrimEnd('=')}";
    }
}
