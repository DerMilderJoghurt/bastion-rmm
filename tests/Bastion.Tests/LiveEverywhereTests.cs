using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Agent.Platform;
using Bastion.Agent.Services;
using Bastion.Server.Agents;
using Bastion.Server.Api;
using Bastion.Server.Firewalls;
using Bastion.Server.Pages.Devices;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bastion.Tests;

/// <summary>Alles steht im Inventar und lässt sich zusätzlich live abfragen (0.106.0): Einzelheiten zu VMs und Containern, Zustand, API, Aktionen und OPNsense.</summary>
public class LiveEverywhereTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);
    private const string Container = """{"id":"abc","name":"web","image":"beispiel:1","imageId":"sha256:abc","state":"running","health":null}""";

    [Fact]
    public void Live_geholte_Einzelheiten_tragen_ihren_eigenen_Zeitpunkt()
    {
        var entry = SnapshotStore.Entry(AgentActions.DockerDetails, "abc", Container, At)!;
        var found = SnapshotStore.FindEntry(entry, "ABC")!.Value;
        Assert.Equal(("abc", At, "web"), (found.Key, found.At!.Value, (string?)found.Data["name"]));
        // Die Seite bekommt nur die Einzelheiten zu sehen, und das Inventar liest den Bereich trotz der Zusatzangabe.
        Assert.DoesNotContain("$at", found.Data.ToJsonString());
        Assert.NotNull(SnapshotStore.Normalize(AgentActions.DockerDetails, entry));
        Assert.Null(SnapshotStore.FindEntry(entry, "anderer"));
        Assert.Null(SnapshotStore.FindEntry(null, "abc"));
        // Aus dem Inventar kommt ein Eintrag ohne eigenen Zeitpunkt, dann gilt der des Bereichs.
        Assert.Null(SnapshotStore.FindEntry($$"""{"abc":{{Container}}}""", "abc")!.Value.At);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("kein JSON")]
    [InlineData("null")]
    public void Unlesbare_Einzelheiten_ersetzen_nichts(string? output) => Assert.Null(SnapshotStore.Entry(AgentActions.DockerDetails, "abc", output, At));

    [Fact]
    public void Snapshots_eines_Gasts_sind_eine_Liste()
    {
        var entry = SnapshotStore.Entry(AgentActions.ProxmoxAllSnapshots, "qemu/100", """[{"name":"vor-update"}]""", At)!;
        Assert.Equal("vor-update", (string?)SnapshotStore.FindEntry(entry, "qemu/100")!.Value.Data[0]!["name"]);
        Assert.NotNull(SnapshotStore.Entry(AgentActions.ProxmoxAllSnapshots, "qemu/100", "[]", At));
    }

    [Fact]
    public void Ein_Eintrag_ersetzt_im_Agent_nur_sich_selbst()
    {
        var all = JsonNode.Parse(GuestDetails.Put("""{"AB-1":{"x":1},"cd-2":{"x":2}}""", "ab-1", """{"x":3}"""))!.AsObject();
        Assert.Equal((2, 3, 2), (all.Count, (int)all["AB-1"]!["x"]!, (int)all["cd-2"]!["x"]!));
        Assert.Equal("""{"AB-1":{"x":1}}""", GuestDetails.Put("""{"AB-1":{"x":1}}""", "ab-1", "kaputt"));
    }

    [Theory]
    [InlineData(AgentActions.ServiceControl, "stop", AgentActions.Services, 0)]
    [InlineData(AgentActions.ServiceControl, "inspect", null, 0)]
    [InlineData(AgentActions.ServiceControl, "deleted", null, 0)]
    [InlineData(AgentActions.LocalUserAction, "disable", AgentActions.LocalUsers, 0)]
    [InlineData(AgentActions.TerminalLogoff, null, AgentActions.TerminalSessions, 0)]
    [InlineData(AgentActions.HyperVAction, "checkpoint", AgentActions.HyperVList, 1)]
    [InlineData(AgentActions.DockerAction, "restart", AgentActions.DockerList, 1)]
    [InlineData(AgentActions.ProxmoxAction, "snapshot", AgentActions.ProxmoxList, 2)]
    // Abfragen lösen nichts aus, sonst drehte es sich im Kreis.
    [InlineData(AgentActions.DockerList, null, null, 0)]
    [InlineData(AgentActions.DockerDetail, null, null, 0)]
    public void Nach_einer_Aktion_liest_Bastion_den_betroffenen_Teil(string kind, string? op, string? list, int details)
    {
        var what = SnapshotRefresh.For(kind, op is null ? new Dictionary<string, string>() : new() { ["op"] = op });
        Assert.Equal((list, details), (what?.List, what?.Details.Count ?? 0));
        if (what is { } w) Assert.Null(SnapshotRefresh.For(w.List, new Dictionary<string, string>()));
    }

    [Fact]
    public void Der_Zustand_laesst_sich_einzeln_abfragen()
    {
        if (!OperatingSystem.IsLinux()) return;
        var data = new InventoryCollector(PlatformInfoFactory.Create(), NullLogger<InventoryCollector>.Instance).Section(LiveSections.Status)!;
        Assert.NotNull(data.Health);
        Assert.Null(data.Hardware);
        Assert.Null(data.Services);
        Assert.Null(data.Drives);
        Assert.Equal(InventoryReasons.Section, data.Sync!.Reason);
    }

    [Fact]
    public void Der_neue_Zustand_ersetzt_nur_was_der_Agent_nennt()
    {
        var was = new AgentHealthDto("default", true, ["Windows Update"], [], HyperV: true, Docker: true, FailedServices: ["alt"], Firewall: "ufw");
        var now = InventoryGaps.Fill(new AgentHealthDto(null, false, null, [], FailedServices: []), was);
        // Der Neustart ist erledigt, also auch seine Gründe.
        Assert.Equal((false, null, 0, true, "ufw"), (now.RebootPending!.Value, now.RebootReasons, now.FailedServices!.Count, now.Docker!.Value, now.Firewall));
        Assert.Equal(["Windows Update"], InventoryGaps.Fill(new AgentHealthDto(null, null, null, []), was).RebootReasons!);
    }

    [Fact]
    public void Aeltere_Agents_kennen_die_neue_Karte_noch_nicht()
    {
        Assert.Equal(AgentFeatures.LiveSectionMinVersion, AgentFeatures.LiveSectionVersion(LiveSections.Drives));
        Assert.Equal(AgentFeatures.LiveStatusMinVersion, AgentFeatures.LiveSectionVersion(LiveSections.Status));
        // Die Version, die es können soll, ist nicht neuer als der Agent, der mitkommt.
        Assert.True(AgentFeatures.Supports(InventoryCollector.AgentVersion, AgentFeatures.LiveStatusMinVersion));
    }

    [Theory]
    [InlineData("list_services")]
    [InlineData("device_software")]
    [InlineData("list_local_users")]
    [InlineData("device_updates")]
    [InlineData("list_autostart")]
    [InlineData("device_firewall")]
    [InlineData("server_roles")]
    [InlineData("list_vms")]
    [InlineData("list_containers")]
    [InlineData("list_guests")]
    [InlineData("list_sessions")]
    [InlineData("device_system")]
    public void API_und_MCP_koennen_live_abfragen(string id)
    {
        var op = Operations.All.Single(o => o.Id == id);
        Assert.Contains("refresh", op.Described.Keys);
        Assert.Contains("refresh", op.NotRequired);
        Assert.True(op.Reads);
    }

    [Fact]
    public void Ein_einzeln_gelesener_Bereich_der_OPNsense_hat_seinen_eigenen_Stand()
    {
        var area = OpnCatalog.Areas[0];
        var state = new OpnState([], []) { Times = new() { [area.Source] = At, ["leases-kea"] = At.AddHours(1) } };
        var times = OpnSenseModel.Times(OpnState.Parse(state.Write())!);
        Assert.Equal(At, times[area.Key]);
        Assert.Equal(At.AddHours(1), times["leases"]);
        Assert.False(times.ContainsKey("legacy"));
        Assert.Empty(OpnSenseModel.Times(new([], [])));
    }
}
