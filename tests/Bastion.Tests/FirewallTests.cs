using Bastion.Agent.Actions;
using Bastion.Server.Pages.Devices;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bastion.Tests;

/// <summary>Reiter „Firewall“ (ab 0.68.0).</summary>
public class FirewallTests
{
    private static readonly FirewallRuleDto Web = new("r1", "Beispiel Web", true, true, true, ["private"], "TCP", "443", Remote: "192.0.2.0/24");
    private static readonly FirewallDto State = new("windows",
        [new("domain", true, "block", "allow", Active: false), new("private", true, "block", "allow", Active: true), new("public", true, "block", "allow", Active: false, Policy: "Gruppenrichtlinie")],
        [Web, Web with { Id = "r2", Name = "Vorgabe", Policy = "Gruppenrichtlinie" }, Web with { Id = "r3", Name = "Mitgeliefert", Builtin = true }], ["domain", "private", "public"]);

    [Fact]
    public void GepacktUndZurueck()
    {
        var back = FirewallDto.Unpack(State.Pack());
        Assert.Equal(State.ToJson(), back!.ToJson());
        Assert.Equal(State.ToJson(), FirewallDto.Parse(State.ToJson())!.ToJson());
        Assert.Null(FirewallDto.Unpack("kein Base64!"));
        Assert.Null(FirewallDto.Unpack(Convert.ToBase64String([1, 2, 3])));
        Assert.Null(FirewallDto.Parse("{}"));
        // Eine kleine Nachricht, die sich riesig auspackt, wird abgelehnt.
        Assert.Null(FirewallDto.Unpack((State with { Note = new string('x', 9 * 1024 * 1024) }).Pack()));
    }

    private sealed class Fake : IFirewall
    {
        public List<string> Log { get; } = [];
        public bool Fail { get; init; }
        public string Kind => "windows";
        public FirewallDto Read() => State;
        private Task Do(string what) { Log.Add(what); return Fail ? throw new InvalidOperationException("kaputt") : Task.CompletedTask; }
        public Task SwitchAsync(FirewallProfileDto profile, bool on) => Do($"{profile.Key}={on}");
        public Task EnableRuleAsync(FirewallRuleDto rule, bool on) => Do($"{rule.Id}={on}");
        public Task AddAsync(FirewallRuleInput rule, FirewallDto state) => Do($"add {rule.Name} {string.Join(',', rule.Port)} {string.Join(',', rule.Remote)}");
        public Task EditAsync(FirewallRuleDto old, FirewallRuleInput rule) => Do($"edit {old.Id} {rule.Name}");
        public Task DeleteAsync(FirewallRuleDto rule) => Do($"delete {rule.Id}");
        public Task<Func<Task>> BackupAsync() { Log.Add("backup"); return Task.FromResult<Func<Task>>(() => { Log.Add("restore"); return Task.CompletedTask; }); }
    }

    private static Dictionary<string, string> Args(params (string Key, string Value)[] args) => args.ToDictionary(a => a.Key, a => a.Value);

    private static Task<AgentActionResult> ChangeAsync(Fake fake, Dictionary<string, string> args, params string?[] probes)
    {
        var n = 0;
        return FirewallActions.ChangeAsync(fake, args, () => Task.FromResult(probes[n++]), NullLogger.Instance);
    }

    [Fact]
    public async Task AendertUndPrueftDieVerbindung()
    {
        var fake = new Fake();
        var result = await ChangeAsync(fake, Args(("op", "profile"), ("profile", "private"), ("on", "0")), null, null);
        Assert.True(result.Ok);
        Assert.Equal(["backup", "private=False"], fake.Log);
        Assert.NotNull(FirewallDto.Unpack(result.Output));
    }

    [Fact]
    public async Task NimmtZurueckWasDenAgentAussperrt()
    {
        var fake = new Fake();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => ChangeAsync(fake, Args(("op", "delete"), ("id", "r1")), null, "Zeitüberschreitung"));
        Assert.StartsWith("Zurückgenommen", ex.Message);
        Assert.Equal(["backup", "delete r1", "restore"], fake.Log);
    }

    [Fact]
    public async Task ScheitertDieAenderungGiltDerAlteStand()
    {
        var fake = new Fake { Fail = true };
        await Assert.ThrowsAsync<InvalidOperationException>(() => ChangeAsync(fake, Args(("op", "rule"), ("id", "r1"), ("on", "0")), null, null));
        Assert.Equal("restore", fake.Log[^1]);
    }

    [Fact]
    public async Task OhneVerbindungVorherWirdNichtsGeaendert()
    {
        var fake = new Fake();
        await Assert.ThrowsAsync<InvalidOperationException>(() => ChangeAsync(fake, Args(("op", "delete"), ("id", "r1")), "kein Netz"));
        Assert.Empty(fake.Log);
    }

    [Theory]
    [InlineData("profile", "public", "")]
    [InlineData("delete", "", "r2")]
    [InlineData("delete", "", "r3")]
    [InlineData("delete", "", "gibt-es-nicht")]
    [InlineData("rule", "", "r2")]
    [InlineData("unsinn", "", "r1")]
    public async Task VorgabenUndUnbekanntesBleibenUnberuehrt(string op, string profile, string id)
    {
        var fake = new Fake();
        await Assert.ThrowsAnyAsync<Exception>(() => ChangeAsync(fake, Args(("op", op), ("profile", profile), ("id", id), ("on", "0")), null, null));
        Assert.Empty(fake.Log);
    }

    private static Dictionary<string, string> Add(string port = "443", string remote = "", string protocol = "TCP", string name = "Neu", string scopes = "", string program = "")
        => Args(("op", "add"), ("name", name), ("dir", "in"), ("action", "allow"), ("scopes", scopes), ("protocol", protocol), ("port", port), ("program", program), ("remote", remote));

    [Theory]
    [InlineData("443", "")]
    [InlineData("80, 443, 5000-5010", "192.0.2.10, 198.51.100.0/24")]
    [InlineData("53", "2001:db8::/32")]
    public async Task LegtAn(string port, string remote)
    {
        var fake = new Fake();
        Assert.True((await ChangeAsync(fake, Add(port, remote), null, null)).Ok);
        Assert.StartsWith("add Neu", fake.Log[^1]);
    }

    [Theory]
    [InlineData("70000", "", "TCP", "Neu", "")]
    [InlineData("20-10", "", "TCP", "Neu", "")]
    [InlineData("443; calc", "", "TCP", "Neu", "")]
    [InlineData("443", "192.0.2.300", "TCP", "Neu", "")]
    [InlineData("443", "192.0.2.0/33", "TCP", "Neu", "")]
    [InlineData("443", "$(calc)", "TCP", "Neu", "")]
    [InlineData("443", "", "", "Neu", "")]
    [InlineData("", "", "XYZ", "Neu", "")]
    [InlineData("443", "", "TCP", "", "")]
    [InlineData("443", "", "TCP", "Neu", "fremd")]
    public async Task LehntFalscheAngabenAb(string port, string remote, string protocol, string name, string scopes)
    {
        var fake = new Fake();
        await Assert.ThrowsAsync<ArgumentException>(() => ChangeAsync(fake, Add(port, remote, protocol, name, scopes), null, null));
        Assert.Empty(fake.Log);
    }

    [Fact]
    public void WindowsRegel()
    {
        var rule = WindowsFirewallRule.Parse("{id}", "v2.31|Action=Block|Active=FALSE|Dir=In|Protocol=6|Profile=Private|Profile=Public|LPort=80|LPort2_10=5000-5010|RA4=192.0.2.0/255.255.255.0|App=C:\\Beispiel\\app.exe|Name=Beispiel|", null, _ => null, null);
        Assert.NotNull(rule);
        Assert.True(rule.In);
        Assert.False(rule.Allow);
        Assert.False(rule.Enabled);
        Assert.Equal("TCP", rule.Protocol);
        Assert.Equal("80, 5000-5010", rule.LocalPort);
        Assert.Equal(["private", "public"], rule.Scopes!);
        Assert.StartsWith("192.0.2.0/24", rule.Remote);
        Assert.Equal(@"C:\Beispiel\app.exe", rule.Program);
    }

    [Fact]
    public void WindowsParameter()
    {
        var input = new FirewallRuleInput("Neu", true, false, ["public"], "TCP", ["80", "5000-5010"], null, []);
        var p = WindowsFirewallRule.Parameters(input, null);
        Assert.Equal(("Neu", "Inbound", "Block", "public", "TCP", "80,5000-5010", "Any"), (p["DisplayName"], p["Direction"], p["Action"], p["Profile"], p["Protocol"], p["LocalPort"], p["RemoteAddress"]));
        // Beim Ändern geht nur an Windows, was anders ist.
        var old = new FirewallRuleDto("{id}", "Neu", true, false, true, ["public"], "TCP", "80, 5000-5010");
        Assert.Empty(WindowsFirewallRule.Parameters(input, old));
        Assert.Equal(["Action"], WindowsFirewallRule.Parameters(input with { Allow = true }, old).Keys);
        Assert.Throws<ArgumentException>(() => WindowsFirewallRule.Parameters(input with { In = false }, old));
        Assert.Throws<ArgumentException>(() => WindowsFirewallRule.Parameters(input with { Name = "Anders" }, old with { Builtin = true }));
    }

    [Fact]
    public void MacRegeln()
    {
        var state = MacFirewall.Parse("Firewall is enabled. (State = 1)", "Total number of apps = 2\n1 : /Applications/Beispiel.app\n             (Allow incoming connections)\n\n2 : /usr/local/bin/dienst\n             (Block incoming connections)\n");
        Assert.True(state.Profiles[0].Enabled);
        Assert.Equal([("Beispiel", true), ("dienst", false)], state.Rules.Select(r => (r.Name, r.Allow)));
    }

    [Fact]
    public void UfwRegeln()
    {
        var state = UfwFirewall.Parse("ENABLED=yes\n", "DEFAULT_INPUT_POLICY=\"DROP\"\nDEFAULT_OUTPUT_POLICY=\"ACCEPT\"\n",
            "Added user rules (see 'ufw status' for running firewall):\nufw allow from 192.0.2.0/24 to any port 5432 proto tcp comment 'Beispiel DB'\nufw deny out 25/tcp\nufw limit OpenSSH\nufw route allow in on eth0 out on eth1\n");
        Assert.True(state.Profiles[0].Enabled);
        Assert.Equal("block", state.Profiles[0].Inbound);
        Assert.Equal(4, state.Rules.Count);
        var db = state.Rules[0];
        Assert.Equal(("Beispiel DB", "5432", "TCP", "192.0.2.0/24"), (db.Name, db.LocalPort, db.Protocol, db.Remote));
        Assert.False(state.Rules[1].In);
        Assert.False(state.Rules[1].Allow);
        Assert.True(state.Rules[3].Locked);
        Assert.Equal(["--force", "delete", "allow", "from", "192.0.2.0/24", "to", "any", "port", "5432", "proto", "tcp"], UfwFirewall.DeleteArguments(db.Id));
        Assert.Equal(["allow", "in", "proto", "tcp", "from", "any", "to", "any", "port", "80,9000:9010", "comment", "Neu"],
            UfwFirewall.AddArguments(new("N'eu", true, true, [], "TCP", ["80", "9000-9010"], null, [])));
    }

    [Fact]
    public void FirewalldZonen()
    {
        var state = FirewalldFirewall.Parse(true, "drop\n  target: DROP\n  services: \n\npublic (default, active)\n  target: default\n  services: dhcpv6-client ssh\n  ports: 8080/tcp\n  rich rules: \n\trule family=\"ipv4\" source address=\"192.0.2.0/24\" port port=\"443\" protocol=\"tcp\" accept\n", "public");
        Assert.Equal(["public"], state.Scopes!);
        Assert.Equal(["dhcpv6-client", "ssh", "8080/tcp"], state.Rules.Take(3).Select(r => r.Name));
        var rich = state.Rules[3];
        Assert.Equal(("443", "TCP", "192.0.2.0/24", true), (rich.LocalPort, rich.Protocol, rich.Remote, rich.Allow));
    }

    [Fact]
    public void EintragImProtokoll()
    {
        Assert.Equal("Privat: aus", DetailsModel.FirewallDetails(Args(("op", "profile"), ("profile", "private"), ("on", "0")), State));
        Assert.Equal("Beispiel Web", DetailsModel.FirewallDetails(Args(("op", "delete"), ("id", "r1")), State));
        Assert.Equal("Neu: eingehend zulassen, TCP, Port 443, alle Gegenstellen", DetailsModel.FirewallDetails(Add(), State));
    }
}
