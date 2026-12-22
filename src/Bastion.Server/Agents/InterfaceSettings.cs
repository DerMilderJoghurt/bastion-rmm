using System.Text.Json;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>Regel für das Agent-Fenster, einmal global und wahlweise eigene je Kunde (ab 0.54.0). Ohne Regel ist es aus.</summary>
public sealed record InterfaceRule
{
    public bool Enabled { get; init; }
    /// <summary>Auch auf Windows Servern anzeigen, die keine Terminalserver sind.</summary>
    public bool Servers { get; init; }
    /// <summary>Auf Terminalservern anzeigen, dort in jeder angemeldeten Sitzung (ab 0.55.0).</summary>
    public bool Terminals { get; init; }
    /// <summary>Benutzer dürfen Windows-Updates installieren, nie auf Servern.</summary>
    public bool UserUpdates { get; init; }
    public IReadOnlyList<string> Sections { get; init; } = InterfaceSections.All;

    public static InterfaceRule? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<InterfaceRule>(json, JsonSerializerOptions.Web)?.Clean(); }
        catch (JsonException) { return null; }
    }

    /// <summary>Nur bekannte Bereiche, in fester Reihenfolge.</summary>
    public InterfaceRule Clean() => this with { Sections = InterfaceSections.All.Where(s => Sections?.Contains(s) == true).ToList() };
    public string ToJson() => JsonSerializer.Serialize(Clean(), JsonSerializerOptions.Web);

    public bool AppliesTo(AgentEntity agent) => Enabled && Sections.Count > 0 && (IsTerminal(agent) ? Terminals && AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.InterfaceTerminalMinVersion) : Servers || agent.EffectiveDeviceType != "Server");
    public bool AllowsUpdates(AgentEntity agent) => UserUpdates && Sections.Contains(InterfaceSections.Updates) && agent.EffectiveDeviceType != "Server" && !IsTerminal(agent);
    private static bool IsTerminal(AgentEntity agent) => HealthStore.Parse(agent.HealthJson)?.TerminalServer == true;
}

public sealed class InterfaceSettings(AgentToolCatalog tools, AgentConnectionTracker tracker, IHubContext<AgentHub, IAgentHubClient> hub)
{
    private const string Key = "agent.interface";
    private const int MaxLogo = 300 * 1024;
    private volatile InterfaceRule _global = new();
    public InterfaceRule Global => _global;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
        => _global = InterfaceRule.Parse(await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct)) ?? new();

    public async Task SaveAsync(BastionDbContext db, InterfaceRule rule, CancellationToken ct)
    {
        rule = rule.Clean();
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = rule.ToJson();
        await db.SaveChangesAsync(ct);
        _global = rule;
    }

    public static bool CanShow(AgentEntity a) => a.OsPlatform == "windows" && a.Architecture == "x64" && AgentFeatures.Supports(a.AgentVersion, AgentFeatures.InterfaceMinVersion);

    /// <summary>Was für dieses Gerät gilt; null, wenn sein Agent das Fenster nicht kann.</summary>
    public async Task<AgentInterfaceDto?> ForAsync(BastionDbContext db, Guid agentId, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().Include(a => a.Site).ThenInclude(s => s!.Customer).FirstOrDefaultAsync(a => a.Id == agentId, ct);
        if (agent is null || !CanShow(agent)) return null;
        var customer = agent.Site?.Customer;
        var rule = InterfaceRule.Parse(customer?.AgentInterfaceJson) ?? Global;
        var on = rule.AppliesTo(agent);
        string? logo = null;
        if (on && customer is not null)
        {
            var image = await db.CustomerLogos.AsNoTracking().Where(l => l.CustomerId == customer.Id && l.Data.Length <= MaxLogo && (l.ContentType == "image/png" || l.ContentType == "image/jpeg"))
                .Select(l => l.Data).FirstOrDefaultAsync(ct);
            if (image is not null) logo = Convert.ToBase64String(image);
        }
        var company = CompanyData.Parse(customer?.CompanyJson);
        return new AgentInterfaceDto(on, rule.Sections, rule.AllowsUpdates(agent), company.LegalName is { Length: > 0 } legal ? legal : customer?.Name ?? "", company.BrandColor, logo,
            DeviceOverview.PublicIpOf(agent.LastRemoteIp) ?? agent.PublicIp);
    }

    /// <summary>Gibt eine geänderte Regel gleich an die verbundenen Agents weiter, alle anderen bekommen sie beim nächsten Verbinden.</summary>
    public async Task PushAsync(BastionDbContext db, IQueryable<AgentEntity> agents, CancellationToken ct)
    {
        var ids = await agents.Where(a => a.OsPlatform == "windows").Select(a => a.Id).ToListAsync(ct);
        foreach (var id in ids.Where(tracker.IsConnected))
        {
            if (await ForAsync(db, id, ct) is not { } config) continue;
            var client = hub.Clients.Group(AgentHub.GroupFor(id));
            await client.ConfigureInterface(config);
            if (config.Enabled && tools.Offer(AgentToolCatalog.Connect, "win-x64") is { } offer) await client.OfferTools([offer]);
        }
    }
}
