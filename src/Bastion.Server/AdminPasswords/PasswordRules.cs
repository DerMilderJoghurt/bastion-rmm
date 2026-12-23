using Bastion.Server.Assignments;
using Bastion.Shared.Contracts;

namespace Bastion.Server.AdminPasswords;

/// <summary>Was mit dem Admin-Konto eines Geräts passiert (ab 0.70.0). Nach dem Update ist überall aus.</summary>
public sealed record PasswordRule : IScopedRule<PasswordRule>
{
    public const string Own = "own", Existing = "existing";
    public const int DefaultDays = 30, DefaultHours = 4, DefaultLength = 20;
    public static readonly int[] DayChoices = [1, 7, 14, 30, 60, 90, 180, 365, 0], HourChoices = [1, 2, 4, 8, 24, 0], LengthChoices = [12, 16, 20, 24, 32];

    public bool Enabled { get; init; }
    /// <summary>own = Bastion legt „bastion-admin“ an, existing = <see cref="Account"/> unter Windows. Mac und Linux bekommen immer das eigene.</summary>
    public string Mode { get; init; } = Own;
    public string Account { get; init; } = "";
    /// <summary>0 = nicht regelmäßig.</summary>
    public int Days { get; init; } = DefaultDays;
    /// <summary>0 = nach dem Ansehen nicht wechseln.</summary>
    public int Hours { get; init; } = DefaultHours;
    public int Length { get; init; } = DefaultLength;

    public PasswordRule Clean()
    {
        var account = (Account ?? "").Trim();
        var existing = Mode == Existing && account.Length > 0;
        return this with
        {
            Mode = existing ? Existing : Own, Account = existing ? account : "",
            Days = DayChoices.Contains(Days) ? Days : DefaultDays, Hours = HourChoices.Contains(Hours) ? Hours : DefaultHours, Length = LengthChoices.Contains(Length) ? Length : DefaultLength,
        };
    }

    public bool UsesExisting(string platform) => Mode == Existing && platform == "windows";
    public string AccountFor(string platform) => UsesExisting(platform) ? Account : AdminAccountStates.OwnAccount;

    public static string DaysText(int days) => days switch { 0 => "Nie", 1 => "Jeden Tag", 7 => "Jede Woche", _ => $"Alle {days} Tage" };
    public static string HoursText(int hours) => hours switch { 0 => "Nicht wechseln", 1 => "Nach 1 Stunde", _ => $"Nach {hours} Stunden" };
    public string Json() => PasswordRules.ToJson(this);
    [System.Text.Json.Serialization.JsonIgnore]
    public string Summary => !Enabled ? "Aus" : $"{DaysText(Days)}{(Hours > 0 ? $", {(Hours == 1 ? "1 Stunde" : $"{Hours} Stunden")} nach dem Ansehen" : "")}";
}

public sealed class PasswordRules() : ScopedRules<PasswordRule>("passwords");
