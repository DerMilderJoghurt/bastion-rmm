using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using Bastion.Agent;
using Bastion.Agent.Channels;
using Bastion.Agent.Services;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Bastion.Tests;

public sealed class ConnectTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly Guid User = Guid.NewGuid();
    private static ConnectSession New(ConnectStore store, string mode = ConnectModes.Device)
        => store.Create(mode, 22, null, Guid.NewGuid(), null, "SRV-01", User, "technik");

    [Fact]
    public void Ticket_works_once_and_expires()
    {
        var clock = new Clock();
        var store = new ConnectStore(clock);
        var s = New(store);
        Assert.Null(store.Claim("falsch"));
        Assert.Null(store.Claim(null));
        Assert.Same(s, store.Claim(s.Ticket));
        Assert.Null(store.Claim(s.Ticket));

        var late = New(store);
        clock.Now += ConnectStore.TicketLifetime + TimeSpan.FromSeconds(1);
        Assert.Null(store.Claim(late.Ticket));
        Assert.Equal("error", late.State);
    }

    [Fact]
    public void Link_belongs_to_the_first_computer_and_keeps_the_ticket()
    {
        var store = new ConnectStore(TimeProvider.System);
        var s = New(store);
        var pc = Guid.NewGuid();
        Assert.Same(s, store.ByTicket(s.Ticket));
        Assert.True(s.TryOpenOn(pc, "PC-01"));
        Assert.False(s.TryOpenOn(Guid.NewGuid(), "PC-02"));
        Assert.False(s.Computer!.Allowed);
        s.Allow();
        Assert.Equal(new ConnectComputer(pc, "PC-01", true), s.Computer);
        Assert.Same(s, store.Claim(s.Ticket));

        var used = New(store);
        store.Claim(used.Ticket);
        Assert.False(used.TryOpenOn(pc, "PC-01"));
    }

    [Theory]
    [InlineData("bastion-connect://open?server=https%3A%2F%2Frmm.example.de&mode=rdp&ticket=T", true)]
    [InlineData("bastion-connect://open/?mode=rdp&ticket=T", true)]
    [InlineData("bastion-connect://install?ticket=T", false)]
    [InlineData("https://open?ticket=T", false)]
    [InlineData("bastion-connect://open?ticket=kurz", false)]
    [InlineData("bastion-connect://open?mode=rdp", false)]
    [InlineData("--help", false)]
    public void Only_real_links_carry_a_ticket(string link, bool valid)
    {
        var ticket = new string('a', 64);
        Assert.Equal(valid ? ticket : null, ConnectLink.TicketOf(link.Replace("=T", "=" + ticket)));
    }

    [Fact]
    public void Shortcut_links_carry_a_code()
    {
        const string link = "bastion-connect://keys?server=https%3A%2F%2Frmm.example.de%2F&code=0f1e2d3c";
        Assert.Equal(("0f1e2d3c", "https://rmm.example.de", null), (ConnectLink.KeysCodeOf(link), ConnectLink.ServerOf(link), ConnectLink.TicketOf(link)));
        Assert.Null(ConnectLink.KeysCodeOf(link.Replace("keys", "open")));
        Assert.Null(ConnectLink.KeysCodeOf(link + "0"));
        Assert.Null(ConnectLink.KeysCodeOf("bastion-connect://keys?code=0F1E2D3C"));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\BastionRMM\\bastion-agent.exe\" open-link \"%1\"", true)]
    [InlineData("\"C:\\Program Files\\Bastion Connect\\bastion-connect.exe\" open \"%1\"", false)]
    public void Links_of_bastion_connect_stay_untouched(string command, bool agent) => Assert.Equal(agent, LinkHandler.IsAgent(command));

    [Fact]
    public void Sessions_belong_to_their_user()
    {
        var store = new ConnectStore(TimeProvider.System);
        var s = New(store);
        store.Claim(s.Ticket);
        Assert.NotNull(store.Find(s.Id, User));
        Assert.Null(store.Find(s.Id, Guid.NewGuid()));
        Assert.Single(store.Active(User));
        Assert.Empty(store.Active(Guid.NewGuid()));
    }

    [Fact]
    public void Several_vpns_run_side_by_side_but_each_target_only_once()
    {
        var store = new ConnectStore(TimeProvider.System);
        Guid device = Guid.NewGuid(), other = Guid.NewGuid(), pc = Guid.NewGuid();
        ConnectSession Open(Guid target, string mode = ConnectModes.Device, string ip = "192.0.2.10", Guid? agent = null)
        {
            var s = store.Create(mode, 22, null, target, null, "SRV-01", User, "technik");
            if (agent is { } a) s.StartOn(a);
            store.Claim(s.Ticket);
            s.Identify(ip, "Bastion-Connect/1.1.0");
            store.ReplaceOlder(s);
            return s;
        }
        var first = Open(device);
        ConnectSession[] beside = [Open(other), Open(device, ConnectModes.Network), Open(device, ip: "192.0.2.11"), Open(device, agent: pc), Open(device, ConnectModes.Rdp), Open(device, ConnectModes.Rdp)];
        Assert.All(beside, s => Assert.False(s.Finished));
        Assert.False(first.Finished);
        var again = Open(device);
        Assert.True(first.Finished);
        Assert.All([again, .. beside], s => Assert.False(s.Finished));
    }

    [Theory]
    [InlineData("Bastion-Connect/1.0.0", false, "1.1.0")]
    [InlineData("Bastion-Connect/1.1.0", false, null)]
    [InlineData("Bastion-Connect/2.0.0", false, null)]
    [InlineData("Mozilla/5.0", false, null)]
    [InlineData("Bastion-Connect/1.0.0", true, null)] // Zusatzprogramm des Agents, das hält er selbst aktuell
    public void Older_program_gets_a_hint(string userAgent, bool onAgent, string? expected)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "VERSION"), "1.1.0\n");
            File.WriteAllText(Path.Combine(dir.FullName, ConnectSetup.FileName), "x");
            var setup = new ConnectSetup(Options.Create(new Bastion.Server.BastionOptions { ConnectPath = dir.FullName }), null!);
            var s = New(new ConnectStore(TimeProvider.System));
            if (onAgent) s.StartOn(Guid.NewGuid());
            Assert.Null(setup.UpdateFor(s));
            s.Identify("192.0.2.10", userAgent);
            Assert.Equal(expected, setup.UpdateFor(s));
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("1.1.0-0a1b2c", true)]
    [InlineData("1.10.0-0a1b2c", true)]
    [InlineData("1.0.0-0a1b2c", false)]
    [InlineData(null, false)]
    [InlineData("kaputt", false)]
    public void Agent_uses_the_programs_windows_only_if_it_has_them(string? version, bool expected) => Assert.Equal(expected, OwnComputer.SupportsWindows(version));

    [Fact]
    public void Reports_of_the_program_are_limited()
    {
        var s = New(new ConnectStore(TimeProvider.System));
        s.Report("kein json"u8);
        s.Report("{\"state\":\"waiting\"}"u8);
        Assert.Equal("waiting", s.State);
        s.Report(Encoding.UTF8.GetBytes("{\"state\":\"connected\",\"address\":\"198.18.1.2\",\"routes\":[{\"remote\":\"192.0.2.0/24\",\"local\":\"198.18.1.0/24\"}]}"));
        Assert.Equal(("connected", "198.18.1.2", 1), (s.State, s.Client!.Address, s.Client.Routes!.Count));
        s.Report(Encoding.UTF8.GetBytes($"{{\"state\":\"error\",\"message\":\"{new string('x', 900)}\"}}"));
        Assert.Equal(("error", 300), (s.State, s.Message!.Length));
        s.Report("{\"state\":\"connected\"}"u8);
        Assert.Equal("error", s.State);
    }

    [Theory]
    [InlineData("root", true), InlineData("FIRMA\\max", true), InlineData("-oProxyCommand=x", false), InlineData("a b", false), InlineData("a\"&calc", false), InlineData("", false)]
    public void Ssh_user_cannot_become_an_option(string user, bool valid) => Assert.Equal(valid, ConnectSession.IsValidUser(user));

    [Fact]
    public void Network_needs_its_own_right_and_agent_gets_the_scope()
    {
        Assert.Equal(Permissions.VpnNetworkTunnel, ConnectModes.Permission(ConnectModes.Network));
        foreach (var mode in new[] { ConnectModes.Ssh, ConnectModes.Rdp }) Assert.Equal(Permissions.VpnDevicePorts, ConnectModes.Permission(mode));
        Assert.Equal(Permissions.VpnDeviceTunnel, ConnectModes.Permission(ConnectModes.Device));
        Assert.Equal("port:2222", ConnectModes.Scope(ConnectModes.Ssh, 2222));
        Assert.Equal("device", ConnectModes.Scope(ConnectModes.Device, 3389));
        Assert.False(ConnectModes.IsValid("anders"));
    }

    [Fact]
    public void Setup_ends_with_server_address()
    {
        var exe = ConnectSetup.Append("MZ"u8.ToArray(), "https://rmm.example.com", "ab");
        Assert.Equal(ConnectSetup.Magic, exe[^ConnectSetup.Magic.Length..]);
        var end = exe.Length - ConnectSetup.Magic.Length - 4;
        var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(exe.AsSpan(end));
        Assert.Equal("{\"url\":\"https://rmm.example.com\",\"thumbprint\":\"ab\"}", Encoding.UTF8.GetString(exe, end - length, length));
    }

    /// <summary>Das Go-Programm und der Agent müssen dieselben Kennungen verwenden.</summary>
    [Fact]
    public void Protocol_matches_the_program()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "BastionRmm.slnx"))) dir = dir.Parent;
        var go = Regex.Matches(File.ReadAllText(Path.Combine(dir!.FullName, "src/Bastion.Connect/proto.go")), @"frame(\w+)\s*=\s*0x([0-9A-F]{2})")
            .ToDictionary(m => m.Groups[1].Value, m => Convert.ToByte(m.Groups[2].Value, 16));
        var expected = new Dictionary<string, byte>
        {
            ["Open"] = RemoteNetProtocol.Open, ["ClientData"] = RemoteNetProtocol.ClientData, ["ClientEOF"] = RemoteNetProtocol.ClientEof, ["ClientClose"] = RemoteNetProtocol.ClientClose,
            ["ClientWindow"] = RemoteNetProtocol.ClientWindow, ["Ping"] = RemoteNetProtocol.Ping, ["State"] = RemoteNetProtocol.ClientState, ["Hello"] = RemoteNetProtocol.Hello,
            ["Opened"] = RemoteNetProtocol.Opened, ["AgentData"] = RemoteNetProtocol.AgentData, ["AgentEOF"] = RemoteNetProtocol.AgentEof, ["AgentClose"] = RemoteNetProtocol.AgentClose,
            ["AgentWindow"] = RemoteNetProtocol.AgentWindow, ["Pong"] = RemoteNetProtocol.Pong, ["Config"] = RemoteNetProtocol.Config, ["Names"] = RemoteNetProtocol.Names,
        };
        Assert.Equal(expected.OrderBy(x => x.Key), go.OrderBy(x => x.Key));
    }

    [Theory]
    [InlineData("windows", "x64", "Workstation", "0.48.0", true), InlineData("windows", "x64", "Server", "0.48.0", false), InlineData("linux", "x64", "Workstation", "0.48.0", false)]
    [InlineData("windows", "arm64", "Workstation", "0.48.0", false), InlineData("windows", "x64", "Workstation", "0.47.0", false)]
    public void Own_computer_must_be_a_current_windows_pc(string os, string arch, string type, string version, bool ok)
        => Assert.Equal(ok, ConnectLauncher.CanBeOwnComputer(new AgentEntity { OsPlatform = os, Architecture = arch, DeviceType = type, AgentVersion = version }));

    [Fact]
    public async Task Agent_opens_nothing_without_confirmation_on_the_pc()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var options = Options.Create(new AgentOptions { DataDirectory = dir.FullName });
            var own = new OwnComputer(options, new AgentStateStore(options, NullLogger<AgentStateStore>.Instance), null!, NullLogger<OwnComputer>.Instance);
            var result = await own.OpenAsync(new Dictionary<string, string> { ["userId"] = User.ToString(), ["mode"] = "device", ["ticket"] = new string('a', 64) });
            Assert.Equal((false, OwnComputerResults.NotLinked), (result.Ok, result.Output));
            Assert.False((await own.OpenAsync(new Dictionary<string, string> { ["mode"] = "x", ["ticket"] = "y" })).Ok);

            own.Save([new OwnComputerLink(User.ToString(), "technik", "PC\\technik")]);
            Assert.Single(own.Load());
            own.Unlink(new Dictionary<string, string> { ["userId"] = User.ToString() });
            Assert.Empty(own.Load());
        }
        finally { dir.Delete(true); }
    }
}
