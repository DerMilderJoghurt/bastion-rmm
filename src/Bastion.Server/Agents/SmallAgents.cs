using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Agents;

/// <summary>
/// Geräte mit dem kleinen Agent in Go (ab 0.81.0): OPNsense, pfSense, NAS, Router und Linux ohne systemd. Er meldet mit jedem Inventar, welche
/// Aufträge und Kanäle er auf diesem System kann. Was nicht dabei ist, bietet Bastion dort nicht an und schickt es auch nicht hin.
/// </summary>
public static class SmallAgents
{
    private const int MaxKnown = 500;
    // Gleiche Systeme melden denselben Text, deshalb reichen wenige Einträge für viele Geräte.
    private static readonly ConcurrentDictionary<string, SmallAgentDto?> Known = new();

    public static SmallAgentDto? Of(AgentEntity agent) => Parse(agent.SmallJson);

    public static SmallAgentDto? Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        if (Known.TryGetValue(json, out var small)) return small;
        try { small = JsonSerializer.Deserialize<SmallAgentDto>(json); }
        catch (JsonException) { small = new(null, null, null, null); }
        if (Known.Count >= MaxKnown) Known.Clear();
        return Known[json] = small;
    }

    /// <summary>Für die Datenbank: gekürzt, sortiert und ohne Fremdes, damit derselbe Agent immer denselben Text ergibt.</summary>
    public static string? Write(SmallAgentDto? small)
    {
        if (small is null) return null;
        static string? Word(string? s) => s is { Length: > 0 and <= 32 } && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') ? s : null;
        static List<string> Words(IReadOnlyList<string>? list) => [.. (list ?? []).Take(200).Select(Word).OfType<string>().Distinct().Order(StringComparer.Ordinal)];
        return JsonSerializer.Serialize(new SmallAgentDto(Word(small.System), Word(small.Service), Words(small.Actions), Words(small.Channels)));
    }

    /// <summary>Kann der Agent diesen Auftrag? Beim großen entscheidet nur seine Version, siehe <see cref="AgentFeatures"/>.</summary>
    public static bool Can(AgentEntity agent, string kind) => Can(agent.SmallJson, kind);
    public static bool Can(string? smallJson, string kind) => Parse(smallJson) is not { } small || small.Actions?.Contains(kind) == true;
    public static bool HasChannel(AgentEntity agent, string kind) => Of(agent) is not { } small || small.Channels?.Contains(kind) == true;

    /// <summary>Checks misst er selbst ab Agent 0.86.0, auch für Netzwerkgeräte.</summary>
    public static bool Measures(string? smallJson) => Can(smallJson, AgentActions.Check);

    /// <summary>Gehört dieser Punkt ins Rechtsklickmenü des Geräts? Schlüssel wie in <see cref="Pages.IndexModel"/>.</summary>
    public static bool Offers(AgentEntity agent, string menuKey) => agent.SmallJson is null || menuKey switch
    {
        "shell" => HasChannel(agent, RemoteChannelKinds.Shell), "files" => HasChannel(agent, RemoteChannelKinds.Files), "tunnel" => HasChannel(agent, RemoteChannelKinds.Tunnel),
        "vpn" or "vpnnet" or "ports" or "scan" => HasChannel(agent, RemoteChannelKinds.Net), "restart" or "shutdown" or "schedule" or "wake" => Can(agent, AgentActions.Restart), "speedtest" => Can(agent, AgentActions.SpeedTest),
        "autostart" or "tasks" => Can(agent, AgentActions.Autostart), "remote" or "rustdesk" or "events" or "registry" or "bitlocker" => false, "checks" => Measures(agent.SmallJson), "script" => Can(agent, AgentActions.ScriptRun), _ => true,
    };

    /// <summary>Auf Firewalls und Routern liegt neben den eigenen Netzen das des Anbieters. Dort muss jedes Netz für das VPN einzeln gewählt werden.</summary>
    public static bool PicksNetworks(AgentEntity agent) => IsFirewall(agent) || SystemOf(agent) == "openwrt";
    /// <summary>OPNsense oder pfSense.</summary>
    public static bool IsFirewall(AgentEntity agent) => SystemOf(agent) is "opnsense" or "pfsense";
    public static bool IsHomeAssistant(AgentEntity agent) => SystemOf(agent) == "homeassistant";
    public static string? SystemOf(AgentEntity agent) => Of(agent)?.System;

    /// <summary>Name für die Geräteseite.</summary>
    public static string SystemName(string? system) => system switch
    {
        "opnsense" => "OPNsense", "pfsense" => "pfSense", "openwrt" => "OpenWrt", "synology" => "Synology DSM", "qnap" => "QNAP", "unraid" => "Unraid",
        "truenas" => "TrueNAS", "alpine" => "Alpine Linux", "freebsd" => "FreeBSD", "homeassistant" => "Home Assistant OS", _ => "Linux",
    };

    public const string Refusal = "Das kann der kleine Agent auf diesem Gerät nicht.";
}
