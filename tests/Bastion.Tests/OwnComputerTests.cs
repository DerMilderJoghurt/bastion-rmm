using System.Text.Json;
using Bastion.Agent;
using Bastion.Agent.Channels;
using Bastion.Agent.Services;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Bastion.Tests;

/// <summary>Eigene Computer: hinzufügen, auswählen und bei der Installation eintragen (ab 0.108.0).</summary>
public sealed class OwnComputerTests : IDisposable
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly Guid User = Guid.NewGuid(), Pc = Guid.NewGuid();
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory();
    public void Dispose() => _dir.Delete(true);

    // ---- Server ----

    [Theory]
    [InlineData("0.104.0", true)]
    [InlineData("0.103.4", false)]
    public void Erst_neue_Agents_koennen_fragen(string version, bool ok)
        => Assert.Equal(ok, OwnComputers.CanAsk(new AgentEntity { Hostname = "PC-01", OsPlatform = "windows", Architecture = "x64", AgentVersion = version }));

    [Fact]
    public void An_einem_Geraet_steht_nur_eine_Frage()
    {
        var clock = new Clock();
        var store = new ConnectStore(clock);
        ConnectSession? Ask(Guid user, Guid pc) => store.AskFor(user, pc, null, "PC-01", "technik", OwnComputers.AskTime);
        var first = Ask(User, Pc)!;
        Assert.Equal(("asking", true, clock.Now + OwnComputers.AskTime), (first.State, first.Own, first.Until!.Value));
        Assert.Null(Ask(Guid.NewGuid(), Pc));
        // Wer ein anderes Gerät fragt, hat die erste Frage aufgegeben. Dort steht das Fenster aber noch.
        Assert.NotNull(Ask(User, Guid.NewGuid()));
        Assert.Equal("ended", first.State);
        Assert.False(first.Added("PC-01", "PC-01\\erika"));
        Assert.Null(Ask(User, Pc));
        clock.Now += OwnComputers.AskTime + TimeSpan.FromSeconds(1);
        var again = Ask(User, Pc)!;
        Assert.True(again.Added("PC-01", "PC-01\\erika"));
        Assert.Equal(("added", ("PC-01", "PC-01\\erika")), (again.State, again.AddedAs!.Value));
    }

    [Fact]
    public void Ein_Download_gilt_eine_Stunde_und_nur_hier()
    {
        var clock = new Clock { Now = DateTimeOffset.UtcNow };
        var claims = new ConnectClaims(new EphemeralDataProtectionProvider(), clock);
        var claim = claims.Create(User);
        Assert.Equal(User, claims.Read(claim)!.Value.UserId);
        Assert.NotEqual(claims.Read(claim)!.Value.SetupId, claims.Read(claims.Create(User))!.Value.SetupId);
        Assert.Null(new ConnectClaims(new EphemeralDataProtectionProvider(), clock).Read(claim));
        foreach (var wrong in new[] { null, "", "x", claim[..^2], new string('a', 2000) }) Assert.Null(claims.Read(wrong));
        clock.Now += ConnectClaims.Lifetime + TimeSpan.FromSeconds(1);
        Assert.Null(claims.Read(claim));
    }

    [Theory]
    [InlineData("windows", "$OwnComputer = '1'")]
    [InlineData("linux", "own='1'")]
    [InlineData("macos", "own='1'")]
    public void Der_Installationsbefehl_traegt_den_Schalter(string os, string line)
    {
        string Script(bool own) => InstallScripts.Build(os, "Muster GmbH", DateTimeOffset.UtcNow.AddHours(1), "https://rmm.example.com/install/x", "https://rmm.example.com", "token", "", own);
        Assert.Contains(line, Script(true));
        Assert.DoesNotContain(line, Script(false));
    }

    // ---- Agent ----

    private OwnComputer Agent(bool own = true)
    {
        var options = Options.Create(new AgentOptions { DataDirectory = _dir.FullName, OwnComputer = own });
        return new(options, new AgentStateStore(options, NullLogger<AgentStateStore>.Instance), null!, NullLogger<OwnComputer>.Instance);
    }
    private string ClaimFile => Path.Combine(_dir.FullName, "own-claim.json");

    [Theory]
    [InlineData("60", 60)]
    [InlineData("1", 15)]
    [InlineData("9999", 120)]
    [InlineData("-5", 60)]
    [InlineData("", 60)]
    public void Die_Frage_steht_nie_zu_kurz_oder_ewig(string text, int seconds) => Assert.Equal(seconds, OwnComputer.SecondsOf(text).TotalSeconds);

    [Fact]
    public void Nur_mit_dem_Schalter_und_einen_Tag_lang()
    {
        Agent(own: false).Registered();
        Assert.False(File.Exists(ClaimFile));
        var agent = Agent();
        agent.Registered();
        Assert.True(agent.ClaimPending(DateTimeOffset.UtcNow));
        Assert.False(agent.ClaimPending(DateTimeOffset.UtcNow + OwnComputer.ClaimTime + TimeSpan.FromMinutes(1)));
        Assert.False(File.Exists(ClaimFile));
        // Von Hand verlängert oder beschädigt gilt nicht.
        File.WriteAllText(ClaimFile, JsonSerializer.Serialize(new { UntilUtc = DateTimeOffset.UtcNow.AddYears(5) }));
        Assert.False(agent.ClaimPending(DateTimeOffset.UtcNow));
        File.WriteAllText(ClaimFile, "{");
        Assert.False(agent.ClaimPending(DateTimeOffset.UtcNow));
        Assert.False(File.Exists(ClaimFile));
    }

    [Fact]
    public async Task Eingetragen_wird_genau_einmal()
    {
        var agent = Agent();
        agent.Registered();
        Assert.False(await agent.ClaimOnceAsync("PC\\erika", _ => Task.FromResult(new OwnComputerClaimDto(OwnComputerClaims.Later))));
        Assert.True(File.Exists(ClaimFile));
        Assert.True(await agent.ClaimOnceAsync("PC\\erika", _ => Task.FromResult(new OwnComputerClaimDto(OwnComputerClaims.Linked, User.ToString(), "technik"))));
        Assert.Equal(new OwnComputerLink(User.ToString(), "technik", "PC\\erika"), Assert.Single(agent.Load()));
        Assert.False(File.Exists(ClaimFile));

        agent.Registered();
        Assert.True(await agent.ClaimOnceAsync("PC\\otto", _ => Task.FromResult(new OwnComputerClaimDto(OwnComputerClaims.Refused, Message: "Dafür liegt nichts mehr vor."))));
        Assert.False(File.Exists(ClaimFile));
        Assert.Equal("PC\\erika", Assert.Single(agent.Load()).Account);
    }
}
