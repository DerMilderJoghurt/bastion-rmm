using Bastion.Server.Data;
using Bastion.Server.Pages.Settings;
using Bastion.Server.Remote;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Bastion.Tests;

/// <summary>Regeln für die Fernwartung, Funktion für Funktion (ab 0.70.3).</summary>
public class RemoteFunctionTests
{
    private static RemoteRule Rule(params (string Key, bool Value)[] allow) => new RemoteRule { InheritAccess = true, Allow = allow.ToDictionary(a => a.Key, a => a.Value) };
    private static RemoteRules.Layer Global(params string[] locked) => new(new RemoteRule { Allow = locked.ToDictionary(k => k, _ => false) }.AsGlobal(), "globaler Standard");

    [Fact]
    public void WithoutRules_EverythingIsAllowed()
    {
        var source = RemoteRules.Merge([Global()]);
        Assert.All(RemoteFunctions.All, f => Assert.All(f.Groups, g => Assert.Null(source.Lock(g, f.Key))));
        Assert.Equal("Alles erlaubt", source.Allowed('s'));
        Assert.True(source.Rule.Declutter);
        Assert.False(source.Rule.LockServer);
        Assert.False(source.Rule.ShowDuration);
    }

    [Fact]
    public void EachFunction_ComesFromTheClosestLayerThatSaysSomething()
    {
        var source = RemoteRules.Merge([new(Rule(("w.shell", true)), "eigene Regel"), new(Rule(("w.shell", false), ("w.files", false)), "Standort „Nord“"), Global("w.registry", "w.files")]);
        Assert.Null(source.Lock('w', RemoteFunctions.Shell));
        Assert.Equal("Gesperrt (Standort „Nord“)", source.Lock('w', RemoteFunctions.Files));
        Assert.Equal("Gesperrt (globaler Standard)", source.Lock('w', RemoteFunctions.Registry));
        Assert.Null(source.Lock('s', RemoteFunctions.Files));
        Assert.Equal("2 gesperrt", source.Allowed('w'));
        Assert.Equal(["Dateibrowser", "Registrierungs-Editor"], source.LockedNames('w'));
    }

    [Fact]
    public void AccessAndNotice_CanBeInheritedWhileFunctionsAreOwn()
    {
        var site = new RemoteRule { Access = RemoteRule.Ask, Notice = false, LockServer = true };
        var source = RemoteRules.Merge([new(Rule(("w.shell", false)), "eigene Regel"), new(site, "Standort „Nord“"), Global()]);
        Assert.Equal((RemoteRule.Ask, false, "Standort „Nord“"), (source.Rule.Access, source.Rule.Notice, source.From));
        Assert.True(source.Rule.LockServer);
        Assert.Equal("Gesperrt (eigene Regel)", source.Lock('w', RemoteFunctions.Shell));
    }

    [Fact]
    public void AssignmentsOfTheSamePriority_TheLockWins_OtherwiseTheHigherPriority()
    {
        RemoteRules.Layer Assigned(bool shell, int priority, string name) => new(Rule(("w.shell", shell)), name, priority);
        Assert.Equal("Gesperrt (B)", RemoteRules.Merge([Assigned(true, 5, "A"), Assigned(false, 5, "B"), Global()]).Lock('w', RemoteFunctions.Shell));
        Assert.Null(RemoteRules.Merge([Assigned(true, 9, "A"), Assigned(false, 5, "B"), Global()]).Lock('w', RemoteFunctions.Shell));
    }

    [Fact]
    public void OldRules_KeepTheirMeaning()
    {
        var old = RemoteRule.Parse("""{"access":"ask","serverAccess":"unattended","seconds":45,"timeout":"connect","nobody":false,"notice":true}""")!;
        Assert.False(old.InheritAccess);
        Assert.Null(old.Allow);
        Assert.Null(old.Declutter);
        var source = RemoteRules.Merge([new(old, "eigene Regel"), Global("w.shell")]);
        Assert.Equal((RemoteRule.Ask, 45, "eigene Regel"), (source.Rule.Access, source.Rule.Seconds, source.From));
        Assert.NotNull(source.Lock('w', RemoteFunctions.Shell));
    }

    [Fact]
    public void ARuleThatSaysEverything_FitsIntoTheColumn()
    {
        var rule = new RemoteRule { Access = RemoteRule.Ask, ServerAccess = RemoteRule.Ask, Seconds = 300, Timeout = RemoteRule.Connect, Declutter = false, LockServer = false, ShowDuration = false, Allow = RemoteFunctions.Keys.ToDictionary(k => k, _ => false) };
        Assert.InRange(rule.ToJson().Length, 1, 2000);
        Assert.Equal(RemoteFunctions.Keys.Count, RemoteRule.Parse(rule.ToJson())!.Allow!.Count);
        Assert.DoesNotContain("ummary", rule.ToJson());
        Assert.Null(RemoteRule.Parse("""{"allow":{"x.shell":false,"w.unknown":true}}""")!.Allow);
    }

    [Fact]
    public void Connect_CountsThePortAndTheTarget()
    {
        Assert.Equal([RemoteFunctions.Ssh], RemoteFunctions.ForConnect(ConnectModes.Ssh, 22, behind: false));
        Assert.Equal([RemoteFunctions.Ssh, RemoteFunctions.Rdp], RemoteFunctions.ForConnect(ConnectModes.Ssh, 3389, behind: false));
        Assert.Contains(RemoteFunctions.Network, RemoteFunctions.ForConnect(ConnectModes.Rdp, 3389, behind: true));
        Assert.Equal([RemoteFunctions.Network], RemoteFunctions.ForConnect(ConnectModes.Network, 0, behind: false));
        Assert.Equal([RemoteFunctions.Vpn], RemoteFunctions.ForConnect(ConnectModes.Device, 0, behind: false));
    }

    [Fact]
    public void NetworkDevices_NeedTheirOwnRuleAndThatOfTheMonitor()
    {
        var (open, closed) = (RemoteRules.Merge([Global()]), RemoteRules.Merge([Global("n.web", "s.vpnnet")]));
        Assert.Empty(new NetworkLocks(open, open, 's').Acts);
        Assert.Equal("Gesperrt (globaler Standard)", new NetworkLocks(closed, null, 's').For(RemoteFunctions.Web));
        var via = new NetworkLocks(open, closed, 's');
        Assert.Null(via.For(RemoteFunctions.Web));
        // SSH und RDP führen durch das Netz des überwachenden Geräts.
        Assert.StartsWith("Am überwachenden Gerät gesperrt", via.For(RemoteFunctions.Ssh));
        Assert.Equal(3, via.Acts.Count());
    }

    private static FormCollection Form(params (string Key, string Value)[] values) => new(values.ToDictionary(v => v.Key, v => new StringValues(v.Value)));

    [Fact]
    public void Form_OwnRule_KeepsWhatIsInherited()
    {
        var before = new RemoteRule { Access = RemoteRule.Ask, Seconds = 60 };
        var rule = RemoteModel.Read(Form(("functions", "1"), ("inheritAccess", "true"), ("fn.w.shell", "0"), ("fn.s.shell", "1"), ("fn.w.files", ""), ("declutter", "0"), ("lockServer", ""), ("showDuration", "1")), before, global: false);
        Assert.Equal((true, RemoteRule.Ask, 60), (rule.InheritAccess, rule.Access, rule.Seconds));
        Assert.Equal(new Dictionary<string, bool> { ["s.shell"] = true, ["w.shell"] = false }, rule.Allow);
        Assert.Equal((false, null, true), (rule.Declutter, rule.LockServer, rule.ShowDuration));
        Assert.True(RemoteModel.Read(Form(("functions", "1"), ("inheritAccess", "true"), ("declutter", "")), new RemoteRule().AsNew(), global: false).SaysNothing);
    }

    [Fact]
    public void Form_Global_MissingSwitchIsOff_ButAnOldPageLocksNothing()
    {
        (string, string)[] on = [.. RemoteFunctions.Keys.Where(k => k != "s.rdp").Select(k => ("fn." + k, "true"))];
        var rule = RemoteModel.Read(Form([("functions", "1"), ("declutter", "true"), .. on]), new RemoteRule().AsGlobal(), global: true).AsGlobal();
        Assert.Equal(["s.rdp"], rule.Allow!.Keys);
        Assert.Equal((true, false, false), (rule.Declutter, rule.LockServer, rule.ShowDuration));
        Assert.Null(RemoteModel.Read(Form(("seconds", "30")), new RemoteRule().AsGlobal(), global: true).AsGlobal().Allow);
    }

    [Fact]
    public void EveryFunction_HasAPermissionThatLeadsToIt()
    {
        var reached = Bastion.Server.Users.Permissions.All.Select(p => RemoteFunctions.For(p.Key)).OfType<string>().ToHashSet();
        string[] connect = [RemoteFunctions.Ssh, RemoteFunctions.Rdp, RemoteFunctions.Vpn];
        Assert.Empty(RemoteFunctions.All.Select(f => f.Key).Except(reached).Except(connect));
    }
}
