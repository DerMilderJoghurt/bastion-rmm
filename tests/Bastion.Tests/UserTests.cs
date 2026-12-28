using System.Buffers.Binary;
using System.Formats.Cbor;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class PermissionTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid();

    [Fact]
    public void FullAccessGrantsEverythingGlobally()
    {
        var access = new EffectiveAccess([(Permissions.FullAccess, null)]);
        Assert.True(access.IsFullAccess);
        foreach (var p in Permissions.All)
        {
            Assert.True(access.HasGlobal(p.Key), p.Key);
            Assert.True(access.Has(p.Key, null));
            Assert.True(access.Has(p.Key, A));
        }
    }

    [Fact]
    public void FullAccessForOneCustomerIsIgnored()
    {
        var access = new EffectiveAccess([(Permissions.FullAccess, A)]);
        Assert.False(access.IsFullAccess);
        Assert.False(access.HasAny(Permissions.UsersManageEdit));
        Assert.False(access.Has(Permissions.DevicesView, A));
    }

    [Fact]
    public void CustomerScopedGrantOnlyAppliesToThatCustomer()
    {
        var access = new EffectiveAccess([(Permissions.RemoteControl, A)]);
        Assert.True(access.Has(Permissions.RemoteControl, A));
        Assert.True(access.Has(Permissions.RemoteView, A));   // eingeschlossen
        Assert.True(access.Has(Permissions.DevicesView, A));  // eingeschlossen
        Assert.False(access.Has(Permissions.RemoteControl, B));
        Assert.False(access.Has(Permissions.DevicesView, null)); // Geräte ohne Standort nur mit globalem Recht
        Assert.False(access.HasGlobal(Permissions.DevicesView));
        Assert.True(access.HasAny(Permissions.DevicesView));
        Assert.Equal([A], access.CustomerIds(Permissions.DevicesView)!);
    }

    [Fact]
    public void GlobalOnlyPermissionsCannotBeScoped()
    {
        var access = new EffectiveAccess([(Permissions.UsersManageEdit, A), (Permissions.AuditView, A), (Permissions.CustomersCreate, A)]);
        Assert.False(access.HasAny(Permissions.UsersManageEdit));
        Assert.False(access.HasAny(Permissions.AuditView));
        Assert.False(access.HasAny(Permissions.CustomersCreate));
    }

    [Fact]
    public void GrantsAddUp()
    {
        var access = new EffectiveAccess([(Permissions.DevicesView, null), (Permissions.DevicesEditName, B)]);
        Assert.Null(access.CustomerIds(Permissions.DevicesView));
        Assert.True(access.Has(Permissions.DevicesView, A));
        Assert.True(access.Has(Permissions.DevicesEditName, B));
        Assert.False(access.Has(Permissions.DevicesEditName, A));
    }

    [Fact]
    public void ImpliedPermissionsExistAndAreScopedConsistently()
    {
        foreach (var p in Permissions.All)
            foreach (var implied in p.Implies)
            {
                var target = Permissions.Find(implied);
                Assert.NotNull(target);
                // Ein beschränkbares Recht darf nur beschränkbare Rechte einschließen, sonst gingen sie pro Kunde verloren.
                if (p.CustomerScoped) Assert.True(target!.CustomerScoped, $"{p.Key} -> {implied}");
            }
    }

    [Fact]
    public void NoneHasNothing()
    {
        Assert.False(EffectiveAccess.None.HasAny(Permissions.DevicesView));
        Assert.Empty(EffectiveAccess.None.CustomerIds(Permissions.DevicesView)!);
    }
}

public class TwoFactorTests
{
    // RFC 6238, Anhang B (SHA-1, Geheimnis "12345678901234567890"), letzte 6 Stellen.
    [Theory]
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1234567890L, "005924")]
    [InlineData(20000000000L, "353130")]
    public void TotpMatchesRfcVectors(long unix, string expected)
    {
        var secret = Encoding.ASCII.GetBytes("12345678901234567890");
        Assert.Equal(expected, Totp.Code(secret, unix / 30));
    }

    [Fact]
    public void TotpAcceptsNeighbourStepsOnlyOnce()
    {
        var secret = Totp.NewSecret();
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var step = Totp.StepAt(now);
        Assert.Equal(step, Totp.Verify(secret, Totp.Code(secret, step), now, 0));
        Assert.Equal(step - 1, Totp.Verify(secret, Totp.Code(secret, step - 1), now, 0));
        Assert.Equal(step + 1, Totp.Verify(secret, Totp.Code(secret, step + 1) , now, 0));
        Assert.Null(Totp.Verify(secret, Totp.Code(secret, step - 2), now, 0));
        // Bereits benutzt: gleicher Schritt gilt nicht noch einmal.
        Assert.Null(Totp.Verify(secret, Totp.Code(secret, step), now, step));
        Assert.Null(Totp.Verify(secret, "12345", now, 0));
        Assert.Equal(step, Totp.Verify(secret, Totp.Code(secret, step)[..3] + " " + Totp.Code(secret, step)[3..], now, 0));
    }

    [Fact]
    public void Base32AndUri()
    {
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Totp.ToBase32(Encoding.ASCII.GetBytes("12345678901234567890")));
        var uri = Totp.Uri("Bastion RMM (rmm.example.com)", "max", Encoding.ASCII.GetBytes("12345678901234567890"));
        Assert.StartsWith("otpauth://totp/Bastion%20RMM%20%28rmm.example.com%29:max?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", uri);
    }

    [Fact]
    public void RecoveryCodesWorkOnce()
    {
        var codes = RecoveryCodes.Generate();
        Assert.Equal(10, codes.Distinct().Count());
        var hashes = codes.Select(RecoveryCodes.Hash).ToArray();
        var rest = RecoveryCodes.Redeem(hashes, codes[3].ToUpperInvariant().Replace("-", " "));
        Assert.NotNull(rest);
        Assert.Equal(9, rest!.Length);
        Assert.Null(RecoveryCodes.Redeem(rest, codes[3]));
        Assert.Null(RecoveryCodes.Redeem(rest, "aaaaa-aaaaa"));
    }

    [Theory]
    [InlineData("kurz", false)]
    [InlineData("aaaaaaaaaaaa", false)]
    [InlineData("max-geheim-2026", false)] // enthält Benutzernamen
    [InlineData("Pferd-Batterie-7", true)]
    public void PasswordPolicy(string password, bool ok)
        => Assert.Equal(ok, Bastion.Server.Users.PasswordPolicy.Check(password, "max") is null);

    [Theory]
    [InlineData("admin", true)]
    [InlineData("max.mustermann@example.com", true)]
    [InlineData("a", false)]
    [InlineData("mit leerzeichen", false)]
    [InlineData("<script>", false)]
    public void Usernames(string name, bool ok) => Assert.Equal(ok, UserService.IsValidUsername(name));
}

public class WebAuthnTests
{
    private const string RpId = "rmm.example.com";
    private const string Origin = "https://rmm.example.com";
    private static readonly Func<string, bool> OriginOk = o => o == Origin;

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
    }

    private static byte[] ClientData(string type, string challenge, string origin = Origin)
        => JsonSerializer.SerializeToUtf8Bytes(new { type, challenge, origin, crossOrigin = false });

    private static byte[] CoseEs256(ECDsa key)
    {
        var p = key.ExportParameters(false);
        var w = new CborWriter(CborConformanceMode.Lax);
        w.WriteStartMap(5);
        w.WriteInt32(1); w.WriteInt32(2);
        w.WriteInt32(3); w.WriteInt32(-7);
        w.WriteInt32(-1); w.WriteInt32(1);
        w.WriteInt32(-2); w.WriteByteString(p.Q.X!);
        w.WriteInt32(-3); w.WriteByteString(p.Q.Y!);
        w.WriteEndMap();
        return w.Encode();
    }

    private static byte[] AuthData(string rpId, byte flags, uint count, byte[]? credentialId = null, byte[]? cose = null)
    {
        var data = new List<byte>(SHA256.HashData(Encoding.UTF8.GetBytes(rpId))) { flags };
        var c = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(c, count);
        data.AddRange(c);
        if (credentialId is not null)
        {
            data.AddRange(new byte[16]);
            data.Add((byte)(credentialId.Length >> 8));
            data.Add((byte)credentialId.Length);
            data.AddRange(credentialId);
            data.AddRange(cose!);
        }
        return data.ToArray();
    }

    private static byte[] Attestation(byte[] authData)
    {
        var w = new CborWriter(CborConformanceMode.Lax);
        w.WriteStartMap(3);
        w.WriteTextString("fmt"); w.WriteTextString("none");
        w.WriteTextString("attStmt"); w.WriteStartMap(0); w.WriteEndMap();
        w.WriteTextString("authData"); w.WriteByteString(authData);
        w.WriteEndMap();
        return w.Encode();
    }

    private static string Challenge(object options)
        => JsonSerializer.SerializeToElement(options).GetProperty("challenge").GetString()!;

    [Fact]
    public void RegisterAndAssertWithEs256()
    {
        var webAuthn = new WebAuthn(new FixedTime(), new Bastion.Server.Branding.BrandSettings());
        var user = Guid.NewGuid();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var credentialId = RandomNumberGenerator.GetBytes(32);

        var (regId, regOptions) = webAuthn.BeginRegistration(user, "max", "", [], RpId);
        var registered = webAuthn.FinishRegistration(regId, user,
            WebAuthn.B64(ClientData("webauthn.create", Challenge(regOptions))),
            WebAuthn.B64(Attestation(AuthData(RpId, 0x41, 0, credentialId, CoseEs256(key)))), OriginOk);
        Assert.NotNull(registered);
        Assert.Equal(credentialId, registered!.CredentialId);

        // Anmeldung
        var (id, options) = webAuthn.BeginAssertion(user, [credentialId], RpId);
        var clientData = ClientData("webauthn.get", Challenge(options));
        var authData = AuthData(RpId, 0x05, 7);
        var signature = key.SignData(authData.Concat(SHA256.HashData(clientData)).ToArray(), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        var count = webAuthn.FinishAssertion(id, user, registered.PublicKey, 0, WebAuthn.B64(clientData), WebAuthn.B64(authData), WebAuthn.B64(signature), OriginOk);
        Assert.Equal(7, count);

        // Gleiche Challenge noch einmal: abgelehnt (einmalig).
        Assert.Null(webAuthn.FinishAssertion(id, user, registered.PublicKey, 0, WebAuthn.B64(clientData), WebAuthn.B64(authData), WebAuthn.B64(signature), OriginOk));
    }

    [Fact]
    public void AssertionRejectsTamperingAndReplays()
    {
        var webAuthn = new WebAuthn(new FixedTime(), new Bastion.Server.Branding.BrandSettings());
        var user = Guid.NewGuid();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var cose = CoseEs256(key);

        long? Try(Func<string, byte[]> clientData, byte[] authData, long stored = 5, Guid? asUser = null, bool badSig = false, Func<string, bool>? origin = null)
        {
            var (id, options) = webAuthn.BeginAssertion(user, [[1, 2, 3]], RpId);
            var cd = clientData(Challenge(options));
            var sig = key.SignData(authData.Concat(SHA256.HashData(cd)).ToArray(), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            if (badSig) sig[^1] ^= 1;
            return webAuthn.FinishAssertion(id, asUser ?? user, cose, stored, WebAuthn.B64(cd), WebAuthn.B64(authData), WebAuthn.B64(sig), origin ?? OriginOk);
        }

        Assert.Equal(6, Try(c => ClientData("webauthn.get", c), AuthData(RpId, 0x01, 6)));
        Assert.Null(Try(c => ClientData("webauthn.get", c), AuthData(RpId, 0x01, 6), badSig: true));
        Assert.Null(Try(c => ClientData("webauthn.get", c), AuthData(RpId, 0x01, 5)));          // Zähler steigt nicht
        Assert.Null(Try(c => ClientData("webauthn.get", c), AuthData("evil.example", 0x01, 6))); // falsche RP-ID
        Assert.Null(Try(c => ClientData("webauthn.get", c), AuthData(RpId, 0x00, 6)));          // ohne Benutzeranwesenheit
        Assert.Null(Try(c => ClientData("webauthn.create", c), AuthData(RpId, 0x01, 6)));       // falscher Typ
        Assert.Null(Try(_ => ClientData("webauthn.get", WebAuthn.B64(new byte[32])), AuthData(RpId, 0x01, 6))); // fremde Challenge
        Assert.Null(Try(c => ClientData("webauthn.get", c, "https://evil.example"), AuthData(RpId, 0x01, 6)));
        Assert.Null(Try(c => ClientData("webauthn.get", c), AuthData(RpId, 0x01, 6), asUser: Guid.NewGuid()));
        Assert.Equal(0, Try(c => ClientData("webauthn.get", c), AuthData(RpId, 0x01, 0), stored: 0)); // Gerät ohne Zähler
    }

    /// <summary>Anmeldung nur mit Passkey (ab 0.68.8): eigene Anfrage, und die Prüfung der Person kommt aus der signierten Antwort.</summary>
    [Fact]
    public void LoginWithoutPasswordReportsUserVerificationAndKeepsRequestsApart()
    {
        var webAuthn = new WebAuthn(new FixedTime(), new Bastion.Server.Branding.BrandSettings());
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var cose = CoseEs256(key);
        (long, bool)? Try(byte flags, string? useId = null)
        {
            var (id, options) = webAuthn.BeginLogin(RpId)!.Value;
            var json = System.Text.Json.JsonSerializer.Serialize(options);
            Assert.Contains("\"userVerification\":\"required\"", json);
            Assert.Contains("\"allowCredentials\":[]", json);
            var cd = ClientData("webauthn.get", Challenge(options));
            var authData = AuthData(RpId, flags, 6);
            var sig = key.SignData(authData.Concat(SHA256.HashData(cd)).ToArray(), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            return webAuthn.FinishLogin(useId ?? id, cose, 5, WebAuthn.B64(cd), WebAuthn.B64(authData), WebAuthn.B64(sig), OriginOk);
        }
        Assert.Equal((6, true), Try(0x05));
        Assert.Equal((6, false), Try(0x01));
        Assert.Null(Try(0x04));
        // Eine Anfrage für den zweiten Faktor zählt hier nicht und umgekehrt.
        Assert.Null(Try(0x05, webAuthn.BeginAssertion(Guid.NewGuid(), [[1]], RpId).RequestId));
        Assert.Null(webAuthn.FinishAssertion(webAuthn.BeginLogin(RpId)!.Value.RequestId, Guid.Empty, cose, 0, "", "", "", OriginOk));
    }

    [Fact]
    public void OriginCheckRequiresSameHostAndHttps()
    {
        var ctx = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        ctx.Request.Host = new Microsoft.AspNetCore.Http.HostString("rmm.example.com");
        var check = WebAuthn.OriginCheck(ctx.Request);
        Assert.True(check("https://rmm.example.com"));
        Assert.False(check("http://rmm.example.com"));
        Assert.False(check("https://other.example.com"));
        ctx.Request.Host = new Microsoft.AspNetCore.Http.HostString("localhost", 8080);
        Assert.True(WebAuthn.OriginCheck(ctx.Request)("http://localhost:8080"));
        Assert.Equal("localhost", new WebAuthn(new FixedTime(), new Bastion.Server.Branding.BrandSettings()).RpIdOf(ctx.Request));
    }
}

public class ViewOnlyRelayTests
{
    private sealed class QueueSocket(IEnumerable<byte[]> incoming) : WebSocket
    {
        private readonly Queue<byte[]> _in = new(incoming);
        public List<byte[]> Sent { get; } = [];
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => WebSocketState.Open;
        public override string? SubProtocol => null;
        public override void Abort() { }
        public override Task CloseAsync(WebSocketCloseStatus s, string? d, CancellationToken ct) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus s, string? d, CancellationToken ct) => Task.CompletedTask;
        public override void Dispose() { }
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken ct)
        {
            if (_in.Count == 0) return Task.FromResult(new WebSocketReceiveResult(0, WebSocketMessageType.Close, true));
            var m = _in.Dequeue();
            m.CopyTo(buffer.Array!, buffer.Offset);
            return Task.FromResult(new WebSocketReceiveResult(m.Length, WebSocketMessageType.Binary, true));
        }
        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType t, bool end, CancellationToken ct)
        {
            Sent.Add(buffer.ToArray());
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ViewerWithoutControlCannotSendInput()
    {
        byte[][] messages =
        [
            [RemoteDesktopProtocol.FrameAck, 1],
            [RemoteDesktopProtocol.MouseMove, 1, 2, 3, 4],
            [RemoteDesktopProtocol.Key, 30, 0, 1],
            [RemoteDesktopProtocol.CtrlAltDel],
            [RemoteDesktopProtocol.Settings, 60],
            [RemoteDesktopProtocol.RefreshFull],
        ];
        var from = new QueueSocket(messages);
        var to = new QueueSocket([]);
        await RelayEndpoints.PumpAsync(from, to, CancellationToken.None, RelayEndpoints.IsAllowedForViewer);
        Assert.Equal([RemoteDesktopProtocol.FrameAck, RemoteDesktopProtocol.Settings, RemoteDesktopProtocol.RefreshFull], to.Sent.Select(m => m[0]));

        var all = new QueueSocket([]);
        await RelayEndpoints.PumpAsync(new QueueSocket(messages), all, CancellationToken.None);
        Assert.Equal(6, all.Sent.Count);
    }
}

public class PageSizeTests
{
    [Theory]
    [InlineData(25, 25)]
    [InlineData(250, 250)]
    [InlineData(0, 25)]
    [InlineData(-5, 25)]
    [InlineData(100000, 25)]
    public void Clean_AllowsOnlyOfferedValues(int input, int expected)
        => Assert.Equal(expected, Bastion.Server.Users.PageSizes.Clean(input));
}
