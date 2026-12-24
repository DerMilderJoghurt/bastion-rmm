using Bastion.Agent.Actions;
using Bastion.Server.Agents;
using Bastion.Server.Queue;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bastion.Tests;

/// <summary>Lokale Gruppen anlegen, umbenennen und löschen, dazu die Gruppen beim Anlegen eines Benutzers (ab 0.71.0).</summary>
public class LocalGroupManageTests
{
    private const string Own = "S-1-5-21-1-2-3-1005", Anna = "S-1-5-21-1-2-3-1001";

    private sealed class Store(params LocalGroupDto[] groups) : IGroupStore
    {
        public List<LocalGroupDto> Groups = [.. groups];
        public bool DomainController { get; init; }
        public IReadOnlyList<LocalGroupDto> Read() => Groups;
        public GroupMemberDto? Resolve(GroupEntry entry) => entry.Short == "anna" ? new(Anna, @"PC\anna", "user", GroupSources.Local) : null;
        public string? Change(string group, string sid, bool add) { Groups = [.. Groups.Select(g => g.Sid == group ? g with { Members = [.. g.Members, new(sid, @"PC\anna", "user", GroupSources.Local)] } : g)]; return null; }
        public string? Create(string name, string comment) { Groups.Add(new("S-1-5-21-1-2-3-1010", name, [], comment)); return null; }
        public string? Edit(string oldName, string name, string comment) { Groups = [.. Groups.Select(g => g.Name == oldName ? g with { Name = name, Comment = comment } : g)]; return null; }
        public string? Delete(string name) { Groups.RemoveAll(g => g.Name == name); return null; }
    }

    private static readonly LocalGroupActions Actions = new(null!, NullLogger<LocalGroupActions>.Instance);
    private static Store New() => new(new(GroupPolicy.Admins, "Administratoren", []), new(Own, "Lager", []));
    private static Dictionary<string, string> A(params (string, string)[] list) => list.ToDictionary(x => x.Item1, x => x.Item2);

    [Fact]
    public void Anlegen_nimmt_gleich_Mitglieder_auf_und_nennt_wer_fehlt()
    {
        var store = New();
        var (error, reply) = Actions.Manage(store, "windows", A(("op", "create"), ("name", " Vertrieb "), ("comment", "Zugriff"), ("members", ".\\anna\n.\\niemand")));
        Assert.Null(error);
        var made = Assert.Single(reply!.Groups!, g => g.Name == "Vertrieb");
        Assert.Equal(("Zugriff", Anna), (made.Comment, Assert.Single(made.Members).Sid));
        Assert.Contains("niemand", reply.Message);
        Assert.NotNull(Actions.Manage(store, "windows", A(("op", "create"), ("name", "VERTRIEB"))).Error);
    }

    [Fact]
    public void Gruppen_des_Systems_bleiben()
    {
        var store = New();
        Assert.NotNull(Actions.Manage(store, "windows", A(("op", "delete"), ("group", GroupPolicy.Admins))).Error);
        Assert.NotNull(Actions.Manage(store, "windows", A(("op", "edit"), ("group", GroupPolicy.Admins), ("name", "Chefs"))).Error);
        Assert.Equal(2, store.Groups.Count);
        Assert.Null(Actions.Manage(store, "windows", A(("op", "edit"), ("group", Own), ("name", "lager"), ("comment", "neu"))).Error);
        Assert.Equal(("lager", "neu"), (store.Groups[1].Name, store.Groups[1].Comment));
        Assert.NotNull(Actions.Manage(store, "windows", A(("op", "edit"), ("group", Own), ("name", "administratoren"))).Error);
        Assert.Null(Actions.Manage(store, "windows", A(("op", "delete"), ("group", Own))).Error);
        // Schon weg: So soll es ja sein. Vorgemerktes darf daran nicht scheitern.
        Assert.Null(Actions.Manage(store, "windows", A(("op", "delete"), ("group", Own))).Error);
        Assert.NotNull(Actions.Manage(new Store { DomainController = true }, "windows", A(("op", "create"), ("name", "x"))).Error);
    }

    [Theory]
    [InlineData("windows", "S-1-5-32-555", "Remotedesktopbenutzer", false)]
    [InlineData("windows", "S-1-5-21-1-2-3-513", "Kein", false)]
    [InlineData("windows", "S-1-5-21-1-2-3-1000", "Lager", true)]
    [InlineData("linux", "gid:27", "sudo", false)]
    [InlineData("linux", "gid:1001", "lager", true)]
    [InlineData("linux", "gid:65534", "nogroup", false)]
    [InlineData("macos", "gid:20", "staff", false)]
    [InlineData("macos", "gid:501", "lager", true)]
    public void Nur_eigene_Gruppen_lassen_sich_aendern(string platform, string id, string name, bool own) => Assert.Equal(own, GroupPolicy.BuiltIn(platform, id, name) is null);

    [Theory]
    [InlineData("windows", "Vertrieb Süd", true)]
    [InlineData("windows", "a/b", false)]
    [InlineData("windows", " . ", false)]
    [InlineData("windows", "", false)]
    [InlineData("linux", "lager-2", true)]
    [InlineData("linux", "Lager", false)]
    [InlineData("linux", "-r", false)]
    public void Namen(string platform, string name, bool ok) => Assert.Equal(ok, GroupPolicy.NameError(platform, name) is null);

    [Fact]
    public void Benutzer_mit_gewaehlten_Gruppen()
    {
        var args = A(("op", "create"), ("name", "max"), ("password", "x"), ("picked", "1"), ("groups", $"{GroupPolicy.Users},{Own}"));
        Assert.Null(LocalUserActions.Validate(args, true, out var env));
        Assert.Equal(("1", $"{GroupPolicy.Users},{Own}"), (env["picked"], env["groups"]));
        // Kennungen landen in PowerShell und usermod, deshalb nichts anderes durchlassen.
        args["groups"] = "Administratoren";
        Assert.NotNull(LocalUserActions.Validate(args, true, out _));
        args["groups"] = "gid:27";
        Assert.NotNull(LocalUserActions.Validate(args, true, out _));
        Assert.Null(LocalUserActions.Validate(args, false, out _));
    }

    [Fact]
    public void Vormerken_und_Agent_Version()
    {
        foreach (var op in new[] { "create", "edit", "delete", "member" }) Assert.True(QueueRules.Allows(AgentActions.LocalGroups, A(("op", op))));
        Assert.Equal("0.79.0", AgentFeatures.MinVersionFor(AgentActions.LocalGroups, A(("op", "create"))));
        Assert.Equal("0.77.0", AgentFeatures.MinVersionFor(AgentActions.LocalGroups, A(("op", "member"))));
    }
}
