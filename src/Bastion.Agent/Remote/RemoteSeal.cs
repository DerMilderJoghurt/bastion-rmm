using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Remote;

/// <summary>
/// Ende-zu-Ende-Verschlüsselung zwischen Browser und Agent, siehe docs/FERNWARTUNG-VERSCHLUESSELUNG.md. Dasselbe in Go: unix/screen/seal.go,
/// im Browser: wwwroot/js/remote-seal.js. Alle drei müssen gleich rechnen.
/// </summary>
internal sealed class RemoteSeal : IDisposable
{
    internal const string Label = "bastion-e2e-1";
    /// <summary>Um so viel wird eine Nachricht länger: Typ, Zähler und Prüfsumme.</summary>
    internal const int Overhead = 1 + 8 + 16;

    private readonly AesGcm _out, _in;
    private ulong _sent, _received;

    /// <summary>Sechs Ziffern, die auf beiden Seiten gleich sein müssen.</summary>
    public string Code { get; }

    internal RemoteSeal(byte[] secret, byte[] salt, bool agent)
    {
        byte[] Key(string purpose, int size) => HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, size, salt, Encoding.ASCII.GetBytes($"{Label} {purpose}"));
        _out = new AesGcm(Key(agent ? "agent" : "browser", 32), 16);
        _in = new AesGcm(Key(agent ? "browser" : "agent", 32), 16);
        Code = (BinaryPrimitives.ReadUInt32BigEndian(Key("code", 4)) % 1_000_000).ToString("000000", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Nicht von mehreren Threads zugleich: Der Zähler muss in der Reihenfolge des Versands steigen.</summary>
    public byte[] Seal(ReadOnlySpan<byte> message)
    {
        var result = new byte[message.Length + Overhead];
        result[0] = RemoteDesktopProtocol.Sealed;
        BinaryPrimitives.WriteUInt64BigEndian(result.AsSpan(1), ++_sent);
        Span<byte> nonce = stackalloc byte[12];
        nonce.Clear();
        result.AsSpan(1, 8).CopyTo(nonce[4..]);
        _out.Encrypt(nonce, message, result.AsSpan(9, message.Length), result.AsSpan(9 + message.Length));
        return result;
    }

    /// <summary>Wirft, wenn jemand etwas geändert, wiederholt, weggelassen oder unverschlüsselt dazwischengeschoben hat.</summary>
    public byte[] Open(ReadOnlySpan<byte> message)
    {
        if (message.Length < Overhead || message[0] != RemoteDesktopProtocol.Sealed || BinaryPrimitives.ReadUInt64BigEndian(message[1..]) != _received + 1)
            throw new CryptographicException("Die Nachricht passt nicht zur Verschlüsselung.");
        Span<byte> nonce = stackalloc byte[12];
        nonce.Clear();
        message.Slice(1, 8).CopyTo(nonce[4..]);
        var result = new byte[message.Length - Overhead];
        _in.Decrypt(nonce, message[9..^16], message[^16..], result);
        _received++;
        return result;
    }

    public void Dispose()
    {
        _out.Dispose();
        _in.Dispose();
    }

    // ---- Schlüsselaustausch ----

    internal sealed record Hello(int V = 0, string? Commit = null, string? Pub = null, string? Id = null, string? Sig = null);

    /// <summary>Der Agent antwortet auf die Zusage des Browsers und bekommt erst danach dessen Schlüssel zu sehen. So kann niemand dazwischen den Code hinrechnen.</summary>
    /// <returns>null, wenn der Browser nicht verschlüsseln kann.</returns>
    public static async Task<RemoteSeal?> AcceptAsync(Guid session, ECDsa identity, Func<Task<byte[]?>> receive, Func<byte[], Task> send)
    {
        var first = Parse(await receive());
        if (first.V == 0) return null;
        if (first.V != 1 || Bytes(first.Commit, 32) is not { } commit) throw new CryptographicException("Unbekannte Verschlüsselung.");
        using var own = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var pub = Point(own.ExportParameters(false));
        var signature = identity.SignData([.. Encoding.ASCII.GetBytes(Label + session.ToString("N")), .. commit, .. pub], HashAlgorithmName.SHA256);
        await send(Message(new Hello(1, null, Convert.ToBase64String(pub), Convert.ToBase64String(Point(identity.ExportParameters(false))), Convert.ToBase64String(signature))));
        if (Bytes(Parse(await receive()).Pub, 65) is not { } theirs || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(theirs), commit))
            throw new CryptographicException("Der Schlüssel des Browsers passt nicht zu seiner Zusage.");
        return Derive(session, own, theirs, theirs, pub, agent: true);
    }

    internal static RemoteSeal Derive(Guid session, ECDiffieHellman own, byte[] theirs, byte[] browserKey, byte[] agentKey, bool agent)
    {
        using var other = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new() { X = theirs[1..33], Y = theirs[33..65] } });
        var secret = own.DeriveRawSecretAgreement(other.PublicKey);
        return new RemoteSeal(secret, SHA256.HashData([.. Encoding.ASCII.GetBytes(session.ToString("N")), .. browserKey, .. agentKey]), agent);
    }

    internal static byte[] Point(ECParameters key) => [4, .. key.Q.X!, .. key.Q.Y!];

    private static byte[]? Bytes(string? text, int length)
    {
        try { return text is not null && Convert.FromBase64String(text) is { } b && b.Length == length && (length != 65 || b[0] == 4) ? b : null; }
        catch (FormatException) { return null; }
    }

    internal static byte[] Message(Hello hello) => [RemoteDesktopProtocol.Handshake, .. JsonSerializer.SerializeToUtf8Bytes(hello, HelperSession.JsonOptions)];

    internal static Hello Parse(byte[]? message)
    {
        if (message is not [RemoteDesktopProtocol.Handshake, ..] || message.Length > 4096) throw new CryptographicException("Der Browser hat den Schlüsselaustausch nicht begonnen.");
        try { return JsonSerializer.Deserialize<Hello>(message.AsSpan(1), HelperSession.JsonOptions) ?? new(); }
        catch (JsonException) { throw new CryptographicException("Der Schlüsselaustausch ist unlesbar."); }
    }

    // ---- Schlüssel des Geräts ----

    /// <summary>Daran erkennt der Browser das Gerät wieder. Liegt neben state.json, den Ordner darf nur SYSTEM oder root lesen.</summary>
    public static ECDsa Identity(string folder)
    {
        var path = Path.Combine(folder, "remote.key");
        if (File.Exists(path))
            try
            {
                var known = ECDsa.Create();
                known.ImportPkcs8PrivateKey(Convert.FromBase64String(File.ReadAllText(path)), out _);
                return known;
            }
            catch (Exception ex) when (ex is FormatException or CryptographicException) { } // beschädigt: neuer Schlüssel, der Browser fragt dann nach
        var fresh = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(temp, Convert.ToBase64String(fresh.ExportPkcs8PrivateKey()));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temp, path, overwrite: true);
        return fresh;
    }
}
