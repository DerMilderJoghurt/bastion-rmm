using System.Security.Cryptography;
using Bastion.Agent.Remote;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Ende-zu-Ende-Verschlüsselung der Fernwartung.</summary>
public sealed class RemoteSealTests
{
    private static readonly Guid Session = Guid.Parse("0190a0b0-0000-7000-8000-000000000001");

    private static async Task<(RemoteSeal Agent, RemoteSeal Browser, RemoteSeal.Hello Answer)> PairAsync(ECDsa identity, Func<byte[], byte[]>? swap = null)
    {
        using var own = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var pub = RemoteSeal.Point(own.ExportParameters(false));
        var steps = new Queue<byte[]>([
            RemoteSeal.Message(new(1, Commit: Convert.ToBase64String(SHA256.HashData(pub)))),
            RemoteSeal.Message(new(1, Pub: Convert.ToBase64String(swap?.Invoke(pub) ?? pub)))]);
        RemoteSeal.Hello? answer = null;
        var agent = await RemoteSeal.AcceptAsync(Session, identity, () => Task.FromResult<byte[]?>(steps.Dequeue()), m => { answer = RemoteSeal.Parse(m); return Task.CompletedTask; });
        var agentKey = Convert.FromBase64String(answer!.Pub!);
        return (agent!, RemoteSeal.Derive(Session, own, agentKey, pub, agentKey, agent: false), answer);
    }

    /// <summary>Dieselben Werte prüft seal_test.go, damit beide Agents und der Browser gleich rechnen.</summary>
    [Fact]
    public void KnownValues()
    {
        using var seal = new RemoteSeal([.. Enumerable.Range(0, 32).Select(i => (byte)i)], [.. Enumerable.Range(0, 32).Select(i => (byte)(255 - i))], agent: true);
        Assert.Equal("356043", seal.Code);
        Assert.Equal("7f000000000000000158b16db0c8930ef640337651d1c5cd28c82bbee274acee", Convert.ToHexStringLower(seal.Seal("Bastion"u8)));
    }

    [Fact]
    public async Task BothSidesUnderstandEachOther()
    {
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var (agent, browser, answer) = await PairAsync(identity);
        Assert.Equal(agent.Code, browser.Code);
        Assert.Matches("^[0-9]{6}$", agent.Code);
        Assert.Equal([1, 2, 3], browser.Open(agent.Seal([1, 2, 3])));
        Assert.Equal([4], agent.Open(browser.Seal([4])));
        Assert.Equal([5], agent.Open(browser.Seal([5])));
        Assert.Equal(RemoteSeal.Point(identity.ExportParameters(false)), Convert.FromBase64String(answer.Id!));
    }

    [Fact]
    public async Task NothingCanBeChangedRepeatedOrInjected()
    {
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var (agent, browser, _) = await PairAsync(identity);
        var first = browser.Seal([RemoteDesktopProtocol.Key, 1]);
        Assert.Throws<CryptographicException>(() => agent.Open([RemoteDesktopProtocol.Key, 1])); // unverschlüsselt dazwischen
        var bent = first.ToArray();
        bent[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => agent.Open(bent));
        Assert.ThrowsAny<CryptographicException>(() => browser.Open(first)); // zurückgespiegelt
        agent.Open(first);
        Assert.Throws<CryptographicException>(() => agent.Open(first)); // wiederholt
        browser.Seal([1]);
        Assert.Throws<CryptographicException>(() => agent.Open(browser.Seal([2]))); // eine fehlt
    }

    [Fact]
    public async Task ASwappedKeyIsRefused()
    {
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var foreign = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        await Assert.ThrowsAsync<CryptographicException>(() => PairAsync(identity, _ => RemoteSeal.Point(foreign.ExportParameters(false))));
        Assert.Null(await RemoteSeal.AcceptAsync(Session, identity, () => Task.FromResult<byte[]?>(RemoteSeal.Message(new())), _ => Task.CompletedTask));
        await Assert.ThrowsAsync<CryptographicException>(() => RemoteSeal.AcceptAsync(Session, identity, () => Task.FromResult<byte[]?>([RemoteDesktopProtocol.Settings, 1, 2]), _ => Task.CompletedTask));
    }

    [Fact]
    public void TheDeviceKeepsItsKey()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            byte[] Key() { using var k = RemoteSeal.Identity(folder); return k.ExportSubjectPublicKeyInfo(); }
            var first = Key();
            Assert.Equal(first, Key());
            File.WriteAllText(Path.Combine(folder, "remote.key"), "kaputt");
            Assert.NotEqual(first, Key());
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>Bei verschlüsselten Sitzungen kann nur noch der Agent durchsetzen, was der Techniker darf.</summary>
    [Fact]
    public void TheAgentEnforcesTheRights()
    {
        var control = new RemoteDesktopRequest(Session, "Test", Deny: [RemoteDesktopProtocol.InputLock]);
        Assert.True(control.Allows(RemoteDesktopProtocol.Key));
        Assert.False(control.Allows(RemoteDesktopProtocol.InputLock));
        var view = new RemoteDesktopRequest(Session, "Test", ViewOnly: true, Deny: [RemoteDesktopProtocol.Record]);
        Assert.True(view.Allows(RemoteDesktopProtocol.FrameAck));
        Assert.False(view.Allows(RemoteDesktopProtocol.Key));
        Assert.False(view.Allows(RemoteDesktopProtocol.Record));
    }
}
