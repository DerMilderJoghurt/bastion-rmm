using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Backups;
using Bastion.Server.Data;
using Bastion.Server.Notifications;
using Bastion.Shared.Contracts;
using SavedJob = Bastion.Server.Backups.BackupJob;

namespace Bastion.Tests;

/// <summary>Ab 0.114.0: Gerät ersetzen, Archiv, VMs ohne Backup und „Problem melden“ als Benachrichtigung.</summary>
public class DeviceCareTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 13, 12, 0, 0, TimeSpan.Zero);
    private static long Ms(double hours) => Now.AddHours(hours).ToUnixTimeMilliseconds();
    private static readonly (Guid Old, Guid New, Guid Other) Id = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

    // ---- Gerät ersetzen ----

    [Theory]
    [InlineData("eq", "in")]
    [InlineData("neq", "notin")]
    [InlineData("in", "in")]
    [InlineData("notin", "notin")]
    public void Das_neue_Geraet_kommt_neben_das_alte(string before, string after)
    {
        FilterNode node = new() { Field = "devicePick", Cmp = before, Value = Id.Old.ToString() }, tree = new() { Op = "and", Items = [new() { Field = "platform", Cmp = "eq", Value = "windows" }, new() { Op = "or", Items = [node] }] };
        Assert.True(DeviceReplace.Extend(tree, Id.Old, Id.New));
        Assert.Equal((after, $"{Id.Old}, {Id.New}"), (node.Cmp, node.Value));
        // Ein zweites Mal ändert nichts mehr.
        Assert.False(DeviceReplace.Extend(tree, Id.Old, Id.New));
    }

    [Fact]
    public void Andere_Bedingungen_bleiben_wie_sie_sind()
    {
        FilterNode node = new() { Field = "devicePick", Cmp = "eq", Value = Id.Other.ToString() }, name = new() { Field = "name", Cmp = "eq", Value = Id.Old.ToString() };
        Assert.False(DeviceReplace.Extend(new() { Op = "and", Items = [node, name] }, Id.Old, Id.New));
        Assert.False(DeviceReplace.Extend((FilterNode?)null, Id.Old, Id.New));
    }

    [Fact]
    public void Eine_Ausnahme_gilt_auch_fuer_das_neue_Geraet()
    {
        List<AssignmentException> list = [new(Id.Old, "Kasse", "tina", Now), new(Kind: "tag", Tag: "Test")];
        var more = DeviceReplace.Beside(list, Id.Old, Id.New)!;
        Assert.Equal((3, Id.New, "Kasse"), (more.Count, more[2].Id, more[2].Note));
        Assert.Null(DeviceReplace.Beside(more, Id.Old, Id.New));
        Assert.Null(DeviceReplace.Beside(list, Id.Other, Id.New));
    }

    [Fact]
    public void Tags_und_Notizen_kommen_dazu_statt_zu_ersetzen()
    {
        AgentEntity from = new() { Tags = ["Büro", "Kasse"] }, to = new() { Tags = ["büro", "Neu"] };
        Assert.Equal(["Kasse"], DeviceReplace.NewTags(from, to));
        Assert.Equal("alt", DeviceReplace.Merge(" alt ", ""));
        Assert.Equal("neu\n\nalt", DeviceReplace.Merge("alt", "neu\n"));
        Assert.Equal("neu\n\nalt", DeviceReplace.Merge("alt", "neu\n\nalt"));
        Assert.Equal("neu", DeviceReplace.Merge("  ", "neu"));
        Assert.Equal(8000, DeviceReplace.Merge(new string('a', 7999), "neu").Length);
    }

    [Fact]
    public void Jeder_Teil_mit_eigener_Wirkung_braucht_sein_Recht()
    {
        string[] free = [DeviceReplace.Tags, DeviceReplace.Fields, DeviceReplace.Notes, DeviceReplace.Contact];
        Assert.All(DeviceReplace.Parts, p => Assert.Equal(free.Contains(p), DeviceReplace.RightOf(p) is null));
    }

    [Fact]
    public void Ins_Archiv_kommt_nur_was_sich_nicht_mehr_meldet()
    {
        Assert.Null(DeviceArchive.Refuse(new(), false));
        Assert.NotNull(DeviceArchive.Refuse(new(), true));
        Assert.NotNull(DeviceArchive.Refuse(new() { RemovalRequestedUtc = Now }, false));
    }

    // ---- VMs ohne Backup ----

    private static readonly long Day = (long)TimeSpan.FromDays(1).TotalMilliseconds;
    private static SavedJob Job(double? good, string product = BackupAreas.ProxmoxVe)
        => new("Nachts", product, null, "ok", null, null, "", "", null, false, null, null, null, null, null, null, null, null, null, null, null, null, null, null, [], [], good is { } g ? Ms(g) : null, Day);
    private static BackupSeen Seen(double? good, string product = BackupAreas.ProxmoxVe) => new(good is { } g ? Ms(g) : null, Day, product, "Nachts");
    private static string State(VmBackups.Facts f) => VmBackups.Judge(f, Now.ToUnixTimeMilliseconds()).State;

    [Fact]
    public void Proxmox_weiss_sicher_ob_eine_VM_gesichert_wird()
    {
        Assert.Equal("none", State(new(null, true, null, null, false)));
        Assert.Equal("ok", State(new(null, true, Job(-10), Seen(-10), false)));
        Assert.Equal("new", State(new(null, true, Job(null), null, false)));
        // Aus dem Job genommen, wie bei der VM, die der Anlass war: gestern lief es noch.
        Assert.Equal("gone", State(new(null, true, null, Seen(-20), false)));
        Assert.Equal("gone", State(new(null, true, Job(-2), Seen(-24 * 6), false)));
        Assert.Equal("gone", State(new(null, true, Job(null), Seen(null), false)));
    }

    [Fact]
    public void Ohne_Wissen_gibt_es_keine_falsche_Warnung()
    {
        Assert.Equal("unknown", State(new(null, false, null, null, false)));
        Assert.Equal("none", State(new(null, false, null, null, true)));
        Assert.Equal("ok", State(new(null, false, null, Seen(-20, BackupAreas.VeeamServer), true)));
        Assert.Equal("gone", State(new(null, false, null, Seen(-24 * 9, BackupAreas.VeeamServer), true)));
        // Sichert sich die VM selbst, zählt das überall.
        Assert.Equal("ok", State(new(Job(-5, BackupAreas.VeeamServer), true, null, null, false)));
        // Ein anderes Programm sichert sie, obwohl sie in keinem Job von Proxmox steckt.
        Assert.Equal("ok", State(new(null, true, null, Seen(-5, BackupAreas.VeeamServer), false)));
    }

    // ---- Problem gemeldet ----

    private static readonly Dictionary<(Guid, string), (DateTimeOffset, short)> Nothing = [];

    [Fact]
    public void Ein_gemeldetes_Problem_kommt_auch_in_der_Wartung_und_einzeln()
    {
        NotifyIncident Report(string key) => new(NotifyEvents.Report, "report:" + key, "report:" + key, 1, "Benutzer meldet ein Problem", "Der Drucker geht nicht.", Now, false) { Device = "PC-01", RemindFrom = 1, Members = [new(NotifyRule.Workstation, [])], Maintained = true };
        List<(NotifyRuleEntity, NotifyRule)> rules = [(new() { Id = Guid.NewGuid(), Name = "Handy", Order = 1, Enabled = true, SinceUtc = Now.AddDays(-1) }, new() { Events = [NotifyEvents.Report], Channel = NotifyChannels.Telegram, To = "1" })];
        var next = NotifyPlan.Next(new(Now, new(), null, new Dictionary<Guid, string>()), rules, [Report("a:1"), Report("a:2"), Report("b:3"), Report("c:4")], [], Nothing, _ => new(false, false, ""));
        Assert.Equal(4, next.Count);
        Assert.All(next, d => Assert.Equal(NotifyEvents.Report, d.Event));
        Assert.Empty(NotifyPlan.Next(new(Now, new(), null, new Dictionary<Guid, string>()), [(rules[0].Item1, rules[0].Item2 with { Events = [NotifyEvents.Offline] })], [Report("a:1")], [], Nothing, _ => new(false, false, "")));
    }
}
