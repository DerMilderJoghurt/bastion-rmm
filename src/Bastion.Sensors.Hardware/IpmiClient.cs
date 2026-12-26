using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Bastion.Sensors.Hardware;

/// <summary>
/// Sitzung über IPMI 2.0 (RMCP+, UDP 623) für ältere Karten ohne Redfish. Angemeldet wird mit dem kleinsten Recht „User“, das reicht zum Lesen.
/// Aufbau nach der Spezifikation „IPMI v2.0 rev. 1.1“, Kapitel 13.
/// </summary>
internal sealed class IpmiClient : IIpmi, IDisposable
{
    public const int UsualPort = 623, MostUser = 16, MostPassword = 20;
    private const byte Ipmi = 0x00, OpenRequest = 0x10, OpenResponse = 0x11, Rakp1 = 0x12, Rakp2 = 0x13, Rakp3 = 0x14, Rakp4 = 0x15;
    /// <summary>Recht „User“, dazu die Bitte, den Benutzer nur am Namen zu suchen.</summary>
    private const byte Role = 0x12, User = 0x02;
    private static readonly TimeSpan[] Waits = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(4)];

    /// <summary>Cipher Suite 17 (SHA-256) und 3 (SHA-1), beide mit AES-128. Ältere oder unverschlüsselte Verfahren benutzt Bastion nicht.</summary>
    private sealed record Suite(byte Auth, byte Integrity, HashAlgorithmName Hash, int CodeLength);
    private static readonly Suite[] Suites = [new(0x03, 0x04, HashAlgorithmName.SHA256, 16), new(0x01, 0x01, HashAlgorithmName.SHA1, 12)];

    private readonly UdpClient _udp;
    private readonly int _port;
    private Suite _suite = Suites[0];
    private uint _mine, _theirs, _sequence;
    private byte _request, _tag;
    private byte[]? _k1, _k2;

    public IpmiClient(IPAddress address, int port)
    {
        _port = port;
        _udp = new(address.AddressFamily);
        try { _udp.Connect(address, port); }
        catch (SocketException) { _udp.Dispose(); throw Silent(); }
    }

    private CardException Silent() => new($"Die Karte antwortet nicht über IPMI (UDP {_port})", other: true);
    private static CardException Refused() => new("Die Karte lehnt die Anmeldung über IPMI ab. Stimmen Benutzer und Kennwort, und darf der Benutzer IPMI über LAN benutzen?");

    // ---- Anmeldung ----

    public async Task OpenAsync(string user, string password, CancellationToken ct)
    {
        var (name, secret) = (Encoding.UTF8.GetBytes(user), Encoding.UTF8.GetBytes(password));
        if (name.Length > MostUser) throw new CardException($"IPMI erlaubt höchstens {MostUser} Zeichen für den Benutzer");
        if (secret.Length > MostPassword) throw new CardException($"IPMI erlaubt höchstens {MostPassword} Zeichen für das Kennwort");
        var answered = false;
        CardException? last = null;
        foreach (var suite in Suites)
        {
            _suite = suite;
            try { if (await LoginAsync(name, secret, ct)) return; answered = true; }
            catch (CardException ex) { last = ex; answered |= !ex.Other; }
        }
        throw last is { Other: false } ? last : answered ? new("Die Karte bietet kein sicheres Verfahren für IPMI an") : Silent();
    }

    /// <returns>false = dieses Verfahren kann die Karte nicht.</returns>
    private async Task<bool> LoginAsync(byte[] name, byte[] secret, CancellationToken ct)
    {
        byte[] Hash(byte[] key, params byte[][] parts) => _suite.Hash == HashAlgorithmName.SHA256 ? HMACSHA256.HashData(key, parts.SelectMany(p => p).ToArray()) : HMACSHA1.HashData(key, parts.SelectMany(p => p).ToArray());
        _mine = BinaryPrimitives.ReadUInt32LittleEndian(RandomNumberGenerator.GetBytes(4)) | 1;
        var mine = Number(_mine);
        var open = await SendAsync(OpenRequest, [++_tag, 0, 0, 0, .. mine, 0, 0, 0, 8, _suite.Auth, 0, 0, 0, 1, 0, 0, 8, _suite.Integrity, 0, 0, 0, 2, 0, 0, 8, 1, 0, 0, 0], OpenResponse, _tag, ct);
        if (open[1] != 0 || open.Length < 12) return open[1] is 0x01 ? throw new CardException("An der Karte sind schon zu viele angemeldet") : false;
        var theirs = open[8..12];
        _theirs = BinaryPrimitives.ReadUInt32LittleEndian(theirs);

        var random = RandomNumberGenerator.GetBytes(16);
        byte[] who = [Role, (byte)name.Length, .. name];
        var second = await SendAsync(Rakp1, [++_tag, 0, 0, 0, .. theirs, .. random, Role, 0, 0, (byte)name.Length, .. name], Rakp2, _tag, ct);
        if (second[1] != 0 || second.Length < 40) throw second[1] == 0x01 ? new CardException("An der Karte sind schon zu viele angemeldet") : Refused();
        var (other, guid, proof) = (second[8..24], second[24..40], second[40..]);
        // Die Karte beweist zuerst, dass sie das Kennwort kennt. Stimmt das nicht, bekommt sie von Bastion nichts, was sich ausprobieren ließe.
        var expected = Hash(secret, mine, theirs, random, other, guid, who);
        if (!CryptographicOperations.FixedTimeEquals(expected, proof.AsSpan(0, Math.Min(proof.Length, expected.Length)))) throw Refused();

        var sik = Hash(secret, random, other, who);
        var fourth = await SendAsync(Rakp3, [++_tag, 0, 0, 0, .. theirs, .. Hash(secret, other, mine, who)], Rakp4, _tag, ct);
        if (fourth[1] != 0) throw Refused();
        var check = Hash(sik, random, theirs, guid)[.._suite.CodeLength];
        if (!CryptographicOperations.FixedTimeEquals(check, fourth.AsSpan(Math.Min(8, fourth.Length), Math.Min(Math.Max(fourth.Length - 8, 0), check.Length)))) throw Refused();
        (_k1, _k2, _sequence) = (Hash(sik, Enumerable.Repeat((byte)1, 20).ToArray()), Hash(sik, Enumerable.Repeat((byte)2, 20).ToArray())[..16], 0);
        // Die Sitzung beginnt bei manchen Karten mit weniger Rechten.
        await CommandAsync(0x06, 0x3B, [User], ct);
        return true;
    }

    public async Task CloseAsync()
    {
        if (_k1 is null) return;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try { await CommandAsync(0x06, 0x3C, Number(_theirs), limit.Token); }
        catch (Exception ex) when (ex is CardException or OperationCanceledException) { }
    }

    private static byte[] Number(uint n) { var b = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, n); return b; }

    // ---- Befehle ----

    /// <summary>Ein Befehl. Code 0 = in Ordnung.</summary>
    public async Task<(byte Code, byte[] Data)> CommandAsync(byte function, byte command, byte[] data, CancellationToken ct, byte lun = 0)
    {
        _request = (byte)((_request + 1) & 0x3F);
        byte[] head = [0x20, (byte)(function << 2 | lun)], body = [0x81, (byte)(_request << 2), command, .. data];
        var answer = await SendAsync(Ipmi, [.. head, Sum(head), .. body, Sum(body)], Ipmi, _request, ct);
        return (answer[6], answer[7..^1]);
    }

    private static byte Sum(byte[] bytes) => (byte)-bytes.Sum(b => b);

    // ---- Pakete ----

    /// <param name="mark">Woran die Antwort zu erkennen ist: laufende Nummer des Befehls oder der Anmeldung.</param>
    private async Task<byte[]> SendAsync(byte type, byte[] payload, byte answer, byte mark, CancellationToken ct)
    {
        foreach (var wait in Waits)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(wait);
            try
            {
                await _udp.SendAsync(Wrap(type, payload), limit.Token);
                while (true)
                    if (Unwrap((await _udp.ReceiveAsync(limit.Token)).Buffer, answer) is { } got && (type == Ipmi ? got.Length >= 8 && got[4] >> 2 == mark && got[5] == payload[5] : got.Length >= 2 && got[0] == mark)) return got;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            // „Port nicht erreichbar“ kommt sofort zurück. Ein neuer Versuch schadet nicht, die Karte startet vielleicht gerade.
            catch (SocketException) { await Task.Delay(500, ct); }
        }
        throw _k1 is null ? Silent() : new CardException("Die Karte hat mitten in der Abfrage aufgehört zu antworten");
    }

    private byte[] Wrap(byte type, byte[] payload)
    {
        var safe = type == Ipmi && _k1 is not null;
        if (safe) (payload, type, _sequence) = (Encrypt(payload), (byte)(type | 0xC0), _sequence + 1);
        List<byte> packet = [0x06, 0, 0xFF, 0x07, 0x06, type, .. Number(safe ? _theirs : 0), .. Number(safe ? _sequence : 0), (byte)payload.Length, (byte)(payload.Length >> 8), .. payload];
        if (!safe) return [.. packet];
        // Der geprüfte Teil beginnt nach den vier Bytes von RMCP und geht mit den zwei Bytes am Ende auf ein Vielfaches von vier auf.
        var pad = (4 - (packet.Count - 4 + 2) % 4) % 4;
        packet.AddRange(Enumerable.Repeat((byte)0xFF, pad));
        packet.AddRange([(byte)pad, 0x07]);
        packet.AddRange(Code([.. packet.Skip(4)]));
        return [.. packet];
    }

    private byte[] Code(byte[] text) => (_suite.Hash == HashAlgorithmName.SHA256 ? HMACSHA256.HashData(_k1!, text) : HMACSHA1.HashData(_k1!, text))[.._suite.CodeLength];

    private byte[]? Unwrap(byte[] p, byte type)
    {
        if (p.Length < 16 || p[3] != 0x07 || p[4] != 0x06 || (p[5] & 0x3F) != type) return null;
        var length = p[14] | p[15] << 8;
        if (p.Length < 16 + length) return null;
        var payload = p[16..(16 + length)];
        if (type != Ipmi || _k1 is null) return (p[5] & 0xC0) == 0 ? payload : null;
        // In einer Sitzung zählt nur, was verschlüsselt und unterschrieben ist.
        if ((p[5] & 0xC0) != 0xC0 || BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(6)) != _mine || p.Length < 16 + length + 2 + _suite.CodeLength) return null;
        var end = p.Length - _suite.CodeLength;
        return CryptographicOperations.FixedTimeEquals(Code(p[4..end]), p.AsSpan(end)) ? Decrypt(payload) : null;
    }

    private byte[] Encrypt(byte[] plain)
    {
        using var aes = Aes.Create();
        aes.Key = _k2!;
        var pad = (16 - (plain.Length + 1) % 16) % 16;
        byte[] full = [.. plain, .. Enumerable.Range(1, pad).Select(i => (byte)i), (byte)pad], iv = RandomNumberGenerator.GetBytes(16);
        return [.. iv, .. aes.EncryptCbc(full, iv, PaddingMode.None)];
    }

    private byte[]? Decrypt(byte[] data)
    {
        if (data.Length < 32 || data.Length % 16 != 0) return null;
        using var aes = Aes.Create();
        aes.Key = _k2!;
        var plain = aes.DecryptCbc(data.AsSpan(16), data.AsSpan(0, 16), PaddingMode.None);
        return plain[^1] < plain.Length ? plain[..(plain.Length - 1 - plain[^1])] : null;
    }

    public void Dispose() => _udp.Dispose();
}
