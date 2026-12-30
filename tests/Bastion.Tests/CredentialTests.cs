using System.Net.WebSockets;
using System.Text.Json;
using Bastion.Server.Credentials;
using Bastion.Server.Data;
using Bastion.Server.Notifications;
using Bastion.Server.Remote;
using Microsoft.AspNetCore.DataProtection;

namespace Bastion.Tests;

/// <summary>Gespeicherte Zugänge für SSH und RDP: für wen sie gelten, was sie verraten und wann sie erinnern.</summary>
public class CredentialTests
{
    private static readonly Guid Customer = Guid.NewGuid(), Site = Guid.NewGuid();
    private static AgentEntity Pc(string? domain, string os = "windows") => new() { Id = Guid.NewGuid(), Hostname = "PC", SiteId = Site, OsPlatform = os, Domain = domain };
    private static CredentialEntity Rdp(string applies = CredentialRules.All) => new() { Id = Guid.NewGuid(), CustomerId = Customer, Kind = ConnectModes.Rdp, Port = 3389, User = "admin", Applies = applies };

    [Theory]
    [InlineData("firma.local", "windows", true)]
    [InlineData("WORKGROUP", "windows", false)]
    [InlineData(null, "windows", false)]
    [InlineData("firma.local", "linux", true)]
    [InlineData("WORKGROUP", "linux", false)]
    public void DomainComesFromTheInventory(string? domain, string os, bool member)
    {
        var pc = Pc(domain, os);
        Assert.Equal(member, CredentialRules.InDomain(pc));
        Assert.Equal(member, CredentialRules.Fits(Rdp(CredentialRules.Domain), pc));
        Assert.Equal(!member, CredentialRules.Fits(Rdp(CredentialRules.Local), pc));
        Assert.True(CredentialRules.Fits(Rdp(), pc));
    }

    [Fact]
    public void FixedTargetsAndOwnOnesAlwaysFit()
    {
        var pc = Pc("WORKGROUP");
        var fix = Rdp(CredentialRules.Domain); fix.Host = "10.0.0.5";
        Assert.True(CredentialRules.Fits(fix, pc));
        var own = Rdp(CredentialRules.Domain); (own.CustomerId, own.AgentId) = (null, pc.Id);
        Assert.True(CredentialRules.Fits(own, pc));
        Assert.True(CredentialRules.Covers(own, pc, null));
        Assert.False(CredentialRules.Covers(own, Pc(null), null));
        Assert.True(CredentialRules.Covers(Rdp(), pc, Customer));
        Assert.False(CredentialRules.Covers(Rdp(), pc, Guid.NewGuid()));
        Assert.False(CredentialRules.Covers(Rdp(), pc, null));
    }

    [Fact]
    public void AddressFollowsTheInventory()
    {
        var json = JsonSerializer.Serialize(new[] { new { Name = "vEthernet", Up = true, IPv4 = new[] { "169.254.1.1", "127.0.0.1" } }, new { Name = "LAN", Up = true, IPv4 = new[] { "10.0.0.7" } }, new { Name = "Alt", Up = false, IPv4 = new[] { "10.0.9.9" } } });
        Assert.Equal(["10.0.0.7", "10.0.9.9"], CredentialRules.Addresses(json));
        Assert.Empty(CredentialRules.Addresses("kein json"));
        var c = Rdp();
        Assert.Null(CredentialRules.Behind(c, ["10.0.0.7"]));
        c.Host = "10.0.0.7";
        Assert.Null(CredentialRules.Behind(c, ["10.0.0.7"]));
        c.Host = "10.0.0.8";
        Assert.Equal("10.0.0.8", CredentialRules.Behind(c, ["10.0.0.7"]));
    }

    [Theory]
    [InlineData("10.0.0.300")]
    [InlineData("server01")]
    [InlineData("10.1")]
    [InlineData("::1")]
    public void OnlyRealAddresses(string host) { var c = Rdp(); c.Host = host; Assert.NotNull(CredentialRules.Problem(c)); }

    [Fact]
    public void WhatACredentialNeeds()
    {
        Assert.Null(CredentialRules.Problem(Rdp()));
        Assert.NotNull(CredentialRules.Problem(new() { Kind = "telnet", User = "x", Port = 23 }));
        var c = Rdp(); c.User = ""; Assert.NotNull(CredentialRules.Problem(c));
        c = Rdp(); c.Port = 0; Assert.NotNull(CredentialRules.Problem(c));
        c = Rdp(); c.Domain = "a\\b"; Assert.NotNull(CredentialRules.Problem(c));
        c = Rdp(); (c.Domain, c.Name) = ("firma.local", "Admin");
        Assert.Equal("Admin (firma.local\\admin)", CredentialRules.Title(c));
    }

    [Fact]
    public void SecretsAreEncryptedAndBoundToTheirCredential()
    {
        var store = new CredentialSecrets(new EphemeralDataProtectionProvider());
        var c = Rdp();
        store.Write(c, new("geheim", "schlüssel", "satz"));
        Assert.True(c is { HasPassword: true, HasKey: true });
        Assert.DoesNotContain("geheim", c.Secrets);
        Assert.Equal(new AccessSecrets("geheim", "schlüssel", "satz"), store.Read(c));
        Assert.Null(store.Read(new() { Id = Guid.NewGuid(), Secrets = c.Secrets }));
        store.Write(c, new());
        Assert.True(c is { HasPassword: false, HasKey: false, Secrets: null });
    }

    [Fact]
    public void NothingSecretInLogs()
    {
        Assert.DoesNotContain("geheim", new AccessSecrets("geheim", "geheim").ToString());
        Assert.DoesNotContain("geheim", new ConnectLogin("a", "b", "geheim").ToString());
        Assert.DoesNotContain("geheim", new ConnectConfig("rdp", "PC", "1", 3389, "a", Password: "geheim").ToString());
    }

    [Fact]
    public void HiddenAtSiteOrDevice()
    {
        var c = Rdp();
        Assert.Null(CredentialBook.HiddenAt(c, []));
        Assert.Equal(CredentialRules.Device, CredentialBook.HiddenAt(c, [new() { CredentialId = c.Id, AgentId = Guid.NewGuid() }]));
        Assert.Equal(CredentialRules.Site, CredentialBook.HiddenAt(c, [new() { CredentialId = c.Id, SiteId = Site }]));
        Assert.Null(CredentialBook.HiddenAt(c, [new() { CredentialId = Guid.NewGuid(), SiteId = Site }]));
        Assert.True(CredentialBook.AllowedFor(c, null));
        c.UserIds = [Customer];
        Assert.True(CredentialBook.AllowedFor(c, Customer));
        Assert.False(CredentialBook.AllowedFor(c, Site));
        Assert.False(CredentialBook.AllowedFor(c, null));
    }

    [Fact]
    public void RemindsFromTheChosenDay()
    {
        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var c = Rdp(); c.UpdatedUtc = now.AddDays(-90);
        Assert.Null(CredentialExpiry.Since(c, now, TimeZoneInfo.Utc));
        (c.ExpiresOn, c.RemindDays) = (new(2027, 1, 10), 14);
        Assert.Null(CredentialExpiry.Since(c, now, TimeZoneInfo.Utc));
        c.RemindDays = 30;
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero), CredentialExpiry.Since(c, now, TimeZoneInfo.Utc));
        c.UpdatedUtc = now.AddHours(-1);
        Assert.Equal(c.UpdatedUtc, CredentialExpiry.Since(c, now, TimeZoneInfo.Utc));
        Assert.Equal(21, CredentialRules.DaysLeft(c, new(2026, 12, 20)));
        Assert.Equal("Zugang läuft morgen ab", CredentialExpiry.Title(1));
        Assert.Contains(NotifyEvents.All, e => e is { Key: NotifyEvents.Credential, Graded: true });
    }

    [Fact]
    public void RdpAnswersAreRead()
    {
        // Eigene Anfragen haben denselben Aufbau wie die Antworten.
        var a = RdpCheck.Parse(RdpCheck.Request([1, 2, 3], [4], null));
        Assert.Equal([1, 2, 3], a.Token!);
        Assert.True(a.Bound);
        Assert.Null(a.Error);
        // Version 6, Fehler 0xC000006D
        var wrong = RdpCheck.Parse([0x30, 0x0D, 0xA0, 0x03, 0x02, 0x01, 0x06, 0xA4, 0x06, 0x02, 0x04, 0xC0, 0x00, 0x00, 0x6D]);
        Assert.Equal(0xC000006Du, wrong.Error);
        Assert.False(wrong.Bound);
    }

    [Fact]
    public async Task MemorySocketsTalkToEachOther()
    {
        var ct = new CancellationTokenSource(5000).Token;
        var (a, b) = MemorySocket.Pair();
        await a.SendAsync(new byte[] { 1, 2, 3, 4, 5 }.AsMemory(), WebSocketMessageType.Binary, true, ct);
        var buffer = new byte[3];
        var first = await b.ReceiveAsync(buffer.AsMemory(), ct);
        Assert.Equal((3, false), (first.Count, first.EndOfMessage));
        var second = await b.ReceiveAsync(buffer.AsMemory(), ct);
        Assert.Equal((2, true), (second.Count, second.EndOfMessage));
        await a.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, ct);
        Assert.Equal(WebSocketMessageType.Close, (await b.ReceiveAsync(buffer.AsMemory(), ct)).MessageType);
    }
}
