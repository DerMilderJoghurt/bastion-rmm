using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;

namespace Bastion.Server.Chat;

/// <summary>Ob und wie an einem Gerät gechattet wird (ab 0.70.0), global oder je Kunde. Nach dem Update ist überall aus.</summary>
public sealed record ChatRule : IScopedRule<ChatRule>
{
    public const int MaxReply = 500, MaxProvider = 60, DefaultDays = 90, DefaultReplyMinutes = 30, DefaultFileMb = 25;
    public const string DefaultReply = "Danke für Ihre Nachricht. Wir melden uns so schnell wie möglich.";
    public const string DefaultDoneText = "Wir haben Ihre Anfrage als erledigt markiert. Ist noch etwas offen, melden Sie sich einfach wieder.";

    public bool Enabled { get; init; }
    public bool SelfWrite { get; init; } = true;
    public bool Terminals { get; init; } = true;
    public bool ShowName { get; init; } = true;
    /// <summary>Name der betreuenden Firma, so sieht ihn der Benutzer.</summary>
    public string Provider { get; init; } = "";
    /// <summary>Aufbewahrung in Tagen, 0 = unbegrenzt. Beim globalen Standard zählt <see cref="LogRetention.Chat"/>.</summary>
    public int Days { get; init; } = DefaultDays;
    public string Reply { get; init; } = DefaultReply;
    /// <summary>In einer offenen Unterhaltung kommt die automatische Antwort, wenn so lange kein Techniker geschrieben hat (ab 0.70.1). 0 = nur am Anfang.</summary>
    public int ReplyMinutes { get; init; } = DefaultReplyMinutes;
    /// <summary>Der Benutzer erfährt, dass seine Unterhaltung auf „Erledigt“ steht (ab 0.71.0).</summary>
    public bool DoneNotice { get; init; } = true;
    public string DoneText { get; init; } = DefaultDoneText;
    /// <summary>Dürfen Benutzer Bilder und Dateien schicken (ab 0.70.1)? Techniker dürfen es immer.</summary>
    public bool UserFiles { get; init; } = true;
    /// <summary>Höchstgröße einer Datei, für beide Seiten.</summary>
    public int FileMb { get; init; } = DefaultFileMb;

    public static LogArea Area => LogRetention.Areas.First(a => a.Key == LogRetention.Chat);

    public static readonly IReadOnlyList<int> ReplyChoices = [5, 15, 30, 60, 120, 240, 0], FileChoices = [5, 10, 25, 50, 100, 250];
    public static string ReplyText(int minutes) => minutes switch { 0 => "Nur am Anfang", < 60 => $"{minutes} Minuten", 60 => "1 Stunde", _ => $"{minutes / 60} Stunden" };
    public long FileBytes => FileMb * 1024L * 1024;

    public ChatRule Clean()
    {
        static string Line(string? text, int max)
        {
            var clean = string.Concat((text ?? "").Select(c => char.IsControl(c) ? ' ' : c)).Trim();
            return clean.Length > max ? clean[..max].TrimEnd() : clean;
        }
        return this with { Days = Area.Allows(Days) ? Days : DefaultDays, Reply = Line(Reply, MaxReply), DoneText = Line(DoneText, MaxReply) is { Length: > 0 } done ? done : DefaultDoneText, Provider = Line(Provider, MaxProvider),
            ReplyMinutes = ReplyChoices.Contains(ReplyMinutes) ? ReplyMinutes : DefaultReplyMinutes, FileMb = FileChoices.Contains(FileMb) ? FileMb : DefaultFileMb };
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
