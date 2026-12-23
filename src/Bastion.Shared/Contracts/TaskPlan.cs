using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bastion.Shared.Contracts;

/// <summary>Eine geplante Aufgabe, wie der Dialog sie anlegt und bearbeitet (ab Agent 0.72.0).</summary>
/// <param name="Kind">Zeitplan, siehe <see cref="TaskKinds"/>.</param>
/// <param name="Command">Windows: Programm. Linux und Mac: Befehl für die Shell. null = beim Bearbeiten unverändert lassen.</param>
/// <param name="Arguments">Nur Windows.</param>
/// <param name="Folder">Nur Windows: Ordner, in dem das Programm startet.</param>
/// <param name="User"><see cref="TaskUsers"/> oder ein Benutzername.</param>
/// <param name="Time">Uhrzeit „HH:mm“ am Gerät.</param>
/// <param name="Date">Tag „yyyy-MM-dd“ bei „Einmalig“.</param>
/// <param name="Minutes">Abstand bei „Regelmäßig“.</param>
/// <param name="Weekdays">1 = Montag bis 7 = Sonntag.</param>
/// <param name="Days">Tage im Monat.</param>
/// <param name="Cron">Zeitplan in der Schreibweise von cron, nur für vorhandene Zeilen aus cron.</param>
/// <param name="Text">Bisheriger Zeitplan als Text, wenn <paramref name="Kind"/> „keep“ ist.</param>
/// <param name="UserText">Bisheriger Benutzer als Text, wenn <paramref name="User"/> „keep“ ist.</param>
/// <param name="Hint">Was beim Bearbeiten zu beachten ist.</param>
public sealed partial record TaskPlanDto(string Name, string Kind, string? Command, string? Arguments = null, string? Folder = null, string User = TaskUsers.System,
    string? Time = null, string? Date = null, int Minutes = 0, IReadOnlyList<int>? Weekdays = null, IReadOnlyList<int>? Days = null, string? Cron = null,
    string? Text = null, string? UserText = null, string? Hint = null)
{
    [GeneratedRegex("""^[^\\/:*?"<>|\p{C}]{1,120}$""")] private static partial Regex NamePattern();
    [GeneratedRegex(@"^(?:@(?:reboot|hourly|daily|midnight|weekly|monthly|yearly|annually)|(?:[0-9A-Za-z*/,\-]+ ){4}[0-9A-Za-z*/,\-]+)$")] private static partial Regex CronPattern();
    [GeneratedRegex(@"^[^\p{C}""/:;|=,+*?<>\[\]]{1,120}$")] private static partial Regex UserPattern();

    public static TaskPlanDto? Parse(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<TaskPlanDto>(json, Packed.Json) is { Name: not null, Kind: not null, User: not null } p ? p : null; }
        catch (JsonException) { return null; }
    }

    public string ToJson() => JsonSerializer.Serialize(this, Packed.Json);

    /// <summary>Was an den Angaben fehlt oder nicht stimmt, sonst null.</summary>
    /// <param name="platform">windows, linux oder macos.</param>
    /// <param name="existing">Beim Bearbeiten darf unverändert bleiben, was Bastion nicht abbilden kann.</param>
    public string? Problem(string platform, bool existing)
    {
        if (!existing && (!NamePattern().IsMatch(Name) || Name.Trim() != Name || Name.EndsWith('.'))) return "Bitte einen Namen angeben, höchstens 120 Zeichen und ohne \\ / : * ? \" < > |.";
        if (Command is null ? !existing : string.IsNullOrWhiteSpace(Command)) return platform == "windows" ? "Bitte ein Programm angeben." : "Bitte einen Befehl angeben.";
        if (new[] { Command, Arguments, Folder }.Any(t => t is not null && (t.Length > 4000 || t.Any(char.IsControl)))) return "Programm und Befehl dürfen höchstens 4000 Zeichen und keine Zeilenumbrüche enthalten.";
        if (User == TaskUsers.Keep ? !existing : User == TaskUsers.SignedIn ? platform != "windows" : !UserPattern().IsMatch(User)) return "Bitte einen gültigen Benutzer angeben.";
        var time = TimeOnly.TryParseExact(Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
        return Kind switch
        {
            TaskKinds.Keep => existing ? null : "Bitte einen Zeitplan wählen.",
            TaskKinds.Manual or TaskKinds.Logon => platform == "windows" ? null : "Diesen Zeitplan gibt es nur unter Windows.",
            TaskKinds.Boot => null,
            TaskKinds.Interval => Minutes is >= 1 and <= 44640 ? null : "Bitte einen Abstand wählen.",
            TaskKinds.Once when platform == "macos" => "Einmalige Aufgaben kennt macOS nicht.",
            TaskKinds.Once => time && DateOnly.TryParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? null : "Bitte Tag und Uhrzeit angeben.",
            TaskKinds.Daily => time ? null : "Bitte eine Uhrzeit angeben.",
            TaskKinds.Weekly => !time ? "Bitte eine Uhrzeit angeben." : Weekdays is { Count: > 0 and <= 7 } w && w.All(d => d is >= 1 and <= 7) ? null : "Bitte mindestens einen Wochentag wählen.",
            TaskKinds.Monthly => !time ? "Bitte eine Uhrzeit angeben." : Days is { Count: > 0 and <= 31 } m && m.All(d => d is >= 1 and <= 31) ? null : "Bitte die Tage im Monat angeben, zum Beispiel 1 oder 1, 15.",
            TaskKinds.Cron => existing && platform == "linux" && Cron is not null && CronPattern().IsMatch(Cron) ? null : "Der Zeitplan passt nicht zur Schreibweise von cron, zum Beispiel 0 3 * * 1-5.",
            _ => "Bitte einen Zeitplan wählen.",
        };
    }

    /// <summary>Angaben, die zum gewählten Zeitplan nicht gehören, weglassen. Tage sortiert und ohne Doppelte.</summary>
    public TaskPlanDto Clean() => this with
    {
        Command = Command?.Trim(), Arguments = Filled(Arguments), Folder = Filled(Folder), User = User.Trim(),
        Time = Kind is TaskKinds.Once or TaskKinds.Daily or TaskKinds.Weekly or TaskKinds.Monthly ? Time : null, Date = Kind == TaskKinds.Once ? Date : null, Minutes = Kind == TaskKinds.Interval ? Minutes : 0,
        Weekdays = Kind == TaskKinds.Weekly ? Weekdays?.Distinct().Order().ToList() : null, Days = Kind == TaskKinds.Monthly ? Days?.Distinct().Order().ToList() : null,
        Cron = Kind == TaskKinds.Cron ? Cron : null, Text = null, UserText = null, Hint = null,
    };

    private static string? Filled(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

public static class TaskKinds
{
    public const string Once = "once", Interval = "interval", Daily = "daily", Weekly = "weekly", Monthly = "monthly", Boot = "boot", Logon = "logon", Manual = "manual", Cron = "cron", Keep = "keep";
}

public static class TaskUsers
{
    /// <summary>„SYSTEM“ unter Windows, sonst root.</summary>
    public const string System = "system";
    /// <summary>Nur Windows: wer gerade angemeldet ist.</summary>
    public const string SignedIn = "users";
    public const string Keep = "keep";
}
