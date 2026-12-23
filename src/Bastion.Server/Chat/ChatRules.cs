using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;

namespace Bastion.Server.Chat;

/// <summary>Ob und wie an einem Gerät gechattet wird (ab 0.70.0), global oder je Kunde. Nach dem Update ist überall aus.</summary>
public sealed record ChatRule : IScopedRule<ChatRule>
{
    public const int MaxReply = 500, MaxProvider = 60, DefaultDays = 90;
    public const string DefaultReply = "Danke für Ihre Nachricht. Wir melden uns so schnell wie möglich.";

    public bool Enabled { get; init; }
    public bool SelfWrite { get; init; } = true;
    public bool Terminals { get; init; } = true;
    public bool ShowName { get; init; } = true;
    /// <summary>Name der betreuenden Firma, so sieht ihn der Benutzer.</summary>
    public string Provider { get; init; } = "";
    /// <summary>Aufbewahrung in Tagen, 0 = unbegrenzt. Beim globalen Standard zählt <see cref="LogRetention.Chat"/>.</summary>
    public int Days { get; init; } = DefaultDays;
    public string Reply { get; init; } = DefaultReply;

    public static IReadOnlyList<int> DayChoices => LogRetention.Areas.First(a => a.Key == LogRetention.Chat).Choices;

    public ChatRule Clean()
    {
        static string Line(string? text, int max)
        {
            var clean = string.Concat((text ?? "").Select(c => char.IsControl(c) ? ' ' : c)).Trim();
            return clean.Length > max ? clean[..max].TrimEnd() : clean;
        }
        return this with { Days = DayChoices.Contains(Days) ? Days : DefaultDays, Reply = Line(Reply, MaxReply), Provider = Line(Provider, MaxProvider) };
    }

    public string Json() => ChatRules.ToJson(this);

    /// <summary>Gilt der Chat an diesem Gerät?</summary>
    public bool AppliesTo(AgentEntity agent)
        => Enabled && Supports(agent) && (Terminals || HealthStore.Parse(agent.HealthJson)?.TerminalServer != true);

    /// <summary>Der Chat braucht dasselbe Fenster wie die Agent-Oberfläche.</summary>
    public static bool Supports(AgentEntity agent) => AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.ChatMinVersion) && InterfaceSettings.CanShow(agent);
}

public sealed class ChatRules() : ScopedRules<ChatRule>(ChatRules.Kind)
{
    public const string Kind = "chat";
}
