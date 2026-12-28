using System.Security.Claims;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;

namespace Bastion.Tests;

/// <summary>Kunden und Standorte samt Geräten löschen (ab 0.98.0).</summary>
public sealed class PlaceDeletionTests
{
    private static readonly DeletionPlace Place = new(Guid.NewGuid(), null, "Muster GmbH", "Muster GmbH", null, null, false);

    [Fact]
    public void Waits_only_for_devices_that_still_have_an_agent()
    {
        DeletionDevice Device(string name, bool network = false, RemovalState? state = null) => new(Guid.NewGuid(), name, "Zentrale", network, false, state);
        var preview = new DeletionPreview(Place, ["Zentrale"], [Device("PC"), Device("REST", state: new(RemovalState.Failed, "x", Gone: true)), Device("KAPUTT", state: new(RemovalState.Failed, "x")), Device("SWITCH", network: true)], null);
        Assert.Equal(["PC", "REST", "KAPUTT"], preview.Agents.Select(d => d.Name));
        Assert.Equal(["PC", "KAPUTT"], preview.Waiting.Select(d => d.Name));

        var page = JsonSerializer.SerializeToElement(preview.ForPage());
        Assert.Equal("entfernen", page.GetProperty("word").GetString());
        Assert.Equal([false, true, false, false], page.GetProperty("devices").EnumerateArray().Select(d => d.GetProperty("gone").GetBoolean()));
    }

    /// <summary>Ein Agent, dessen Gerät gelöscht ist, darf nichts mehr außer sich abmelden. Ein normaler darf alles.</summary>
    [Theory]
    [InlineData(true, nameof(IAgentHubServer.UninstallStarted), true)]
    [InlineData(true, nameof(IAgentHubServer.ConfirmUninstall), true)]
    [InlineData(true, nameof(IAgentHubServer.Heartbeat), false)]
    [InlineData(false, nameof(IAgentHubServer.Heartbeat), true)]
    public async Task Deleted_agent_may_only_uninstall(bool removed, string method, bool allowed)
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity(removed ? [new Claim(RemovedAgents.Claim, "1")] : [], "test"));
        var call = new HubInvocationContext(new Caller(user), new EmptyServices(), new NoHub(), typeof(AgentHub).GetMethod(method)!, []);
        var ran = false;
        await new RemovedAgentFilter().InvokeMethodAsync(call, _ => { ran = true; return ValueTask.FromResult<object?>(null); });
        Assert.Equal(allowed, ran);
    }

    private sealed class NoHub : Hub;

    private sealed class EmptyServices : IServiceProvider { public object? GetService(Type type) => null; }

    private sealed class Caller(ClaimsPrincipal user) : HubCallerContext
    {
        public override string ConnectionId => "1";
        public override string? UserIdentifier => null;
        public override ClaimsPrincipal User => user;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override Microsoft.AspNetCore.Http.Features.IFeatureCollection Features { get; } = new Microsoft.AspNetCore.Http.Features.FeatureCollection();
        public override CancellationToken ConnectionAborted => default;
        public override void Abort() { }
    }
}
