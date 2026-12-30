using System.Formats.Asn1;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;

namespace Bastion.Server.Credentials;

/// <summary>
/// Prüft einen Zugang für RDP mit genau einem Anmeldeversuch, ohne eine Sitzung zu öffnen (ab 0.113.0).
/// Das ist der Anfang jeder RDP-Verbindung mit „Authentifizierung auf Netzwerkebene“ (CredSSP, MS-CSSP): erst TLS, darin NTLM.
/// Vor dem letzten Schritt, der dem Server das Kennwort gibt, ist Schluss.
/// </summary>
public static class RdpCheck
{
    private const string NotRdp = "Auf diesem Port antwortet kein Remotedesktop.";
    private const int Hybrid = 2, Tls = 1, Version = 6;

    /// <param name="port">Port eines <see cref="NetTunnel"/> auf 127.0.0.1.</param>
    /// <returns>Warum nicht, null = angemeldet.</returns>
    public static async Task<string?> TryAsync(int port, string user, string domain, string password, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try { return await RunAsync(port, user, domain, password, limit.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return "RDP antwortet nicht rechtzeitig."; }
        // Ältere Server sagen nicht warum, sie legen einfach auf.
        catch (Exception ex) when (ex is IOException or SocketException) { return "Der Server hat die Anmeldung abgebrochen. Meist stimmen Benutzer oder Kennwort nicht."; }
        catch (Exception ex) when (ex is AuthenticationException or AsnContentException or InvalidDataException or CryptographicException) { return "Der Server antwortet anders als erwartet. Verbinde dich einmal, um den Zugang zu prüfen."; }
    }

    private static async Task<string?> RunAsync(int port, string user, string domain, string password, CancellationToken ct)
    {
        using var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(IPAddress.Loopback, port, ct);
        var plain = client.GetStream();

        // X.224-Anfrage: Wir können TLS und CredSSP.
        await plain.WriteAsync(new byte[] { 3, 0, 0, 19, 14, 0xE0, 0, 0, 0, 0, 0, 1, 0, 8, 0, Tls | Hybrid, 0, 0, 0 }, ct);
        var head = new byte[4];
        try { await plain.ReadExactlyAsync(head, ct); }
        catch (Exception ex) when (ex is IOException or SocketException) { return NotRdp; }
        if (head[0] != 3) return NotRdp;
        var answer = new byte[Math.Clamp((head[2] << 8 | head[3]) - 4, 0, 512)];
        await plain.ReadExactlyAsync(answer, ct);
        if (answer.Length < 15) return "Dieses Gerät verlangt keine Anmeldung auf Netzwerkebene. Deshalb lässt sich der Zugang nur beim Verbinden prüfen.";
        if (answer[7] == 3) return "Der Server nimmt die Verbindung so nicht an. Verbinde dich einmal, um den Zugang zu prüfen.";
        if (answer[7] != 2 || (answer[11] & Hybrid) == 0) return "Dieses Gerät verlangt keine Anmeldung auf Netzwerkebene. Deshalb lässt sich der Zugang nur beim Verbinden prüfen.";

        byte[] publicKey = [];
        // Zertifikate für RDP sind fast immer selbst ausgestellt. Das Kennwort verlässt den Server hier nicht, NTLM beweist nur, dass er es kennt.
        await using var stream = new SslStream(plain, false, (_, certificate, _, _) => { publicKey = certificate?.GetPublicKey() ?? []; return true; });
        await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "rdp", EnabledSslProtocols = SslProtocols.None, CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck }, ct);

        using var ntlm = new NegotiateAuthentication(new NegotiateAuthenticationClientOptions
        {
            Package = "NTLM", Credential = new NetworkCredential(user, password, domain), TargetName = "TERMSRV/rdp",
            RequiredProtectionLevel = ProtectionLevel.EncryptAndSign, AllowedImpersonationLevel = System.Security.Principal.TokenImpersonationLevel.Impersonation,
        });
        var first = ntlm.GetOutgoingBlob([], out _);
        if (first is null) return "Bastion kann NTLM auf diesem Server nicht benutzen. Verbinde dich einmal, um den Zugang zu prüfen.";
        await SendAsync(stream, first, null, null, ct);
        var challenge = await ReadAsync(stream, ct);
        if (challenge.Error is { } early) return Reason(early);
        if (challenge.Token is null) throw new InvalidDataException();
        var proof = ntlm.GetOutgoingBlob(challenge.Token, out var status);
        if (proof is null || status is not (NegotiateAuthenticationStatusCode.Completed or NegotiateAuthenticationStatusCode.ContinueNeeded)) throw new InvalidDataException();

        // Ab Version 5 wird der öffentliche Schlüssel des Servers über einen Hash gebunden, davor direkt.
        var nonce = RandomNumberGenerator.GetBytes(32);
        var bound = Math.Min(challenge.Version, Version) >= 5 ? SHA256.HashData([.. "CredSSP Client-To-Server Binding Hash\0"u8, .. nonce, .. publicKey]) : publicKey;
        var wrapped = new System.Buffers.ArrayBufferWriter<byte>();
        if (ntlm.Wrap(bound, wrapped, true, out _) != NegotiateAuthenticationStatusCode.Completed) throw new InvalidDataException();
        await SendAsync(stream, proof, wrapped.WrittenSpan.ToArray(), nonce, ct);
        var last = await ReadAsync(stream, ct);
        return last.Error is { } wrong ? Reason(wrong) : last.Bound ? null : throw new InvalidDataException();
    }

    private static string Reason(uint code) => code switch
    {
        0xC000006D or 0xC000006A or 0xC0000064 => "Benutzer oder Kennwort stimmen nicht.",
        0xC0000234 => "Das Konto ist gesperrt.",
        0xC0000072 => "Das Konto ist deaktiviert.",
        0xC0000193 => "Das Konto ist abgelaufen.",
        0xC0000071 => "Das Kennwort ist abgelaufen.",
        0xC0000224 => "Das Kennwort muss vor der Anmeldung geändert werden.",
        0xC000006E or 0xC000015B => "Das Konto darf sich an diesem Gerät nicht über RDP anmelden.",
        0xC000006F => "Das Konto darf sich zu dieser Zeit nicht anmelden.",
        0xC0000418 => "Auf dem Gerät ist NTLM gesperrt. Deshalb lässt sich der Zugang nur beim Verbinden prüfen.",
        0xC000005E => "Das Gerät erreicht gerade keinen Domänencontroller.",
        _ => $"Der Server lehnt die Anmeldung ab (Code 0x{code:X8}).",
    };

    /// <summary>TSRequest: Version, NTLM-Token, gebundener Schlüssel, Zufallswert.</summary>
    internal static byte[] Request(byte[]? token, byte[]? bound, byte[]? nonce)
    {
        var w = new AsnWriter(AsnEncodingRules.DER);
        static Asn1Tag Tag(int n) => new(TagClass.ContextSpecific, n, true);
        using (w.PushSequence())
        {
            using (w.PushSequence(Tag(0))) w.WriteInteger(Version);
            if (token is not null) using (w.PushSequence(Tag(1))) using (w.PushSequence()) using (w.PushSequence()) using (w.PushSequence(Tag(0))) w.WriteOctetString(token);
            if (bound is not null) using (w.PushSequence(Tag(3))) w.WriteOctetString(bound);
            if (nonce is not null) using (w.PushSequence(Tag(5))) w.WriteOctetString(nonce);
        }
        return w.Encode();
    }

    internal sealed record Answer(int Version, byte[]? Token, uint? Error, bool Bound);

    internal static Answer Parse(byte[] data)
    {
        var list = new AsnReader(data, AsnEncodingRules.BER).ReadSequence();
        var (version, token, error, bound) = (0, (byte[]?)null, (uint?)null, false);
        while (list.HasData)
        {
            var tag = list.PeekTag().TagValue;
            var part = list.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, tag, true));
            switch (tag)
            {
                case 0: version = (int)part.ReadInteger(); break;
                case 1: token = part.ReadSequence().ReadSequence().ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)).ReadOctetString(); break;
                case 3: bound = part.ReadOctetString().Length > 0; break;
                case 4: error = unchecked((uint)(long)part.ReadInteger()); break;
            }
        }
        return new(version, token, error is 0 ? null : error, bound);
    }

    private static async Task SendAsync(Stream stream, byte[]? token, byte[]? bound, byte[]? nonce, CancellationToken ct)
    {
        await stream.WriteAsync(Request(token, bound, nonce), ct);
        await stream.FlushAsync(ct);
    }

    private static async Task<Answer> ReadAsync(Stream stream, CancellationToken ct)
    {
        var head = new byte[2];
        await stream.ReadExactlyAsync(head, ct);
        if (head[0] != 0x30) throw new InvalidDataException();
        byte[] size = [];
        var length = (int)head[1];
        if (length >= 0x80)
        {
            if ((length & 0x7F) is not (>= 1 and <= 3 and var count)) throw new InvalidDataException();
            await stream.ReadExactlyAsync(size = new byte[count], ct);
            length = size.Aggregate(0, (sum, b) => sum << 8 | b);
        }
        if (length > 64 * 1024) throw new InvalidDataException();
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, ct);
        return Parse([.. head, .. size, .. body]);
    }
}
