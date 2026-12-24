using System.Security.Claims;
using Bastion.Server.Agents;
using Bastion.Server.Auth;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;

namespace Bastion.Server.Demo;

/// <summary>Steht in der Demo an der Stelle der echten Verbindungen: Was der Server an ein Gerät schickt, landet bei <see cref="DemoDevice"/>.</summary>
public sealed class DemoHub(DemoWorld world) : IHubContext<AgentHub, IAgentHubClient>, IHubClients<IAgentHubClient>, IGroupManager
{
    private static readonly IAgentHubClient Nobody = new DemoDevice(null, Guid.Empty);
    private const string Prefix = "demo:";
    public static string ConnectionOf(Guid agent) => Prefix + agent.ToString("N");

    private IAgentHubClient Of(string name) => name.Split(':') is [_, var id] && Guid.TryParse(id, out var agent) && world.IsOnline(agent) ? new DemoDevice(world, agent) : Nobody;

    public IHubClients<IAgentHubClient> Clients => this;
    public IGroupManager Groups => this;
    public IAgentHubClient Client(string connectionId) => Of(connectionId);
    public IAgentHubClient Group(string groupName) => Of(groupName);
    // An mehrere zugleich schickt der Server nur Einstellungen, die in der Demo kein Gerät braucht.
    public IAgentHubClient All => Nobody;
    public IAgentHubClient AllExcept(IReadOnlyList<string> excluded) => Nobody;
    IAgentHubClient IHubClients<IAgentHubClient>.Clients(IReadOnlyList<string> connectionIds) => Nobody;
    IAgentHubClient IHubClients<IAgentHubClient>.Groups(IReadOnlyList<string> groupNames) => Nobody;
    public IAgentHubClient GroupExcept(string groupName, IReadOnlyList<string> excluded) => Nobody;
    public IAgentHubClient User(string userId) => Nobody;
    public IAgentHubClient Users(IReadOnlyList<string> userIds) => Nobody;
    public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken ct = default) => Task.CompletedTask;
    public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>Damit <see cref="AgentConnectionTracker"/> das Gerät für verbunden hält.</summary>
    internal sealed class Connection(Guid agent, Action<Guid>? aborted = null) : HubCallerContext
    {
        public override string ConnectionId { get; } = ConnectionOf(agent);
        public override string? UserIdentifier => null;
        public override ClaimsPrincipal? User { get; } = new(new ClaimsIdentity([new Claim(AgentAuthenticationHandler.AgentIdClaim, agent.ToString())], "demo"));
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() => aborted?.Invoke(agent);
    }

    /// <summary>Gegenstelle beim Anlegen der Daten: Was der Server daraufhin ans Gerät schicken will, geht nirgendwohin.</summary>
    internal sealed class Silence : IHubCallerClients<IAgentHubClient>
    {
        public IAgentHubClient Caller => Nobody;
        public IAgentHubClient Others => Nobody;
        public IAgentHubClient All => Nobody;
        public IAgentHubClient OthersInGroup(string groupName) => Nobody;
        public IAgentHubClient AllExcept(IReadOnlyList<string> excluded) => Nobody;
        public IAgentHubClient Client(string connectionId) => Nobody;
        public IAgentHubClient Clients(IReadOnlyList<string> connectionIds) => Nobody;
        public IAgentHubClient Group(string groupName) => Nobody;
        public IAgentHubClient GroupExcept(string groupName, IReadOnlyList<string> excluded) => Nobody;
        public IAgentHubClient Groups(IReadOnlyList<string> groupNames) => Nobody;
        public IAgentHubClient User(string userId) => Nobody;
        public IAgentHubClient Users(IReadOnlyList<string> userIds) => Nobody;
    }
}
