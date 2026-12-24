using Bastion.Server.Assignments;
using Bastion.Shared.Contracts;

namespace Bastion.Server.AdminPasswords;

/// <summary>Was mit dem Admin-Konto eines Geräts passiert (ab 0.70.0). Nach dem Update ist überall aus.</summary>
public sealed record PasswordRule : IScopedRule<PasswordRule>
{
    public const string Own = "own", Existing = "existing";
    public const int DefaultDays = 30, DefaultHours = 4, DefaultLength = 20, DefaultOffline = 15, DefaultOpen = 60;
    /// <summary>Wert von <see cref="Hours"/> für „Sofort“: sobald das Fenster mit dem Kennwort zu ist.</summary>
    public const int AtOnce = -1;
    /// <summary>Grenzen für eigene Werte (ab 0.70.1). Zu den Zeichen kommen Bindestriche, zusammen nehmen das alle Systeme und auch ältere Agents.</summary>
    public const int MaxDays = 3650, MaxHours = 30 * 24, MinLength = 12, MaxLength = 64, MinMinutes = 5, MaxOpen = 1440, MaxOffline = 7 * 1440;
    public static readonly int[] DayChoices = [1, 7, 14, 30, 60, 90, 180, 365, 0], HourChoices = [AtOnce, 1, 2, 4, 8, 24, 0], LengthChoices = [12, 16, 20, 24, 32],
        OfflineChoices = [5, 15, 30, 60, 120, 240, 480, 1440, 0], OpenChoices = [15, 30, 60, 120, 240, 480];

    public bool Enabled { get; init; }
    /// <summary>own = Bastion legt <see cref="OwnName"/> an, existing = <see cref="Account"/> unter Windows. Mac und Linux bekommen immer das eigene.</summary>
    public string Mode { get; init; } = Own;
    public string Account { get; init; } = "";
    /// <summary>Name des eigenen Kontos (ab 0.70.1). Auf Mac und Linux in kleinen Buchstaben.</summary>
    public string OwnName { get; init; } = AdminAccountStates.OwnAccount;
    /// <summary>0 = nicht regelmäßig.</summary>
    public int Days { get; init; } = DefaultDays;
    /// <summary>0 = nach dem Ansehen nicht wechseln, <see cref="AtOnce"/> = sofort.</summary>
    public int Hours { get; init; } = DefaultHours;
    public int Length { get; init; } = DefaultLength;
    /// <summary>Wer ein Kennwort ansieht, muss einen Grund nennen (ab 0.70.1).</summary>
    public bool AskReason { get; init; } = true;
    /// <summary>Eigenes Konto bei der Windows-Anmeldung ausblenden, bis jemand das Kennwort ansieht.</summary>
    public bool Hide { get; init; }
    /// <summary>Eigenes Konto abschalten, bis jemand das Kennwort ansieht.</summary>
    public bool OnDemand { get; init; }
    /// <summary>Vorschlag, wie lange das Konto nach dem Ansehen benutzbar ist, in Minuten.</summary>
    public int OpenMinutes { get; init; } = DefaultOpen;
    /// <summary>Ohne Verbindung zum Server macht der Agent das Konto nach so vielen Minuten selbst benutzbar, 0 = nie.</summary>
    public int OfflineMinutes { get; init; } = DefaultOffline;

    public PasswordRule Clean()
    {
        var account = (Account ?? "").Trim();
        var existing = Mode == Existing && account.Length > 0;
        return this with
        {
            Mode = existing ? Existing : Own, Account = existing ? account : "",
            OwnName = AdminAccountStates.IsOwnName(OwnName?.Trim()) ? OwnName!.Trim() : AdminAccountStates.OwnAccount,
            OpenMinutes = OpenMinutes is >= MinMinutes and <= MaxOpen ? OpenMinutes : DefaultOpen, OfflineMinutes = OfflineMinutes is 0 or >= MinMinutes and <= MaxOffline ? OfflineMinutes : DefaultOffline,
            Days = Days is >= 0 and <= MaxDays ? Days : DefaultDays, Hours = Hours is >= AtOnce and <= MaxHours ? Hours : DefaultHours, Length = Length is >= MinLength and <= MaxLength ? Length : DefaultLength,
        };
    }

    public bool UsesExisting(string platform) => Mode == Existing && platform == "windows";
    public string AccountFor(string platform) => UsesExisting(platform) ? Account : AdminAccountStates.NameFor(OwnName, platform == "windows");
    [System.Text.Json.Serialization.JsonIgnore]
    public string AccountText => Mode == Existing ? Account : OwnName;
    /// <summary>Muss jemand das Konto erst freigeben, bevor er sich damit anmelden kann? Ausblenden gibt es nur unter Windows.</summary>
    public bool Restricted(string platform) => !UsesExisting(platform) && (OnDemand || Hide && platform == "windows");

    public static string DaysText(int days) => days switch { 0 => "Nie", 1 => "Jeden Tag", 7 => "Jede Woche", _ => $"Alle {days} Tage" };
    public static string HoursText(int hours) => hours switch { 0 => "Nicht wechseln", AtOnce => "Sofort", 1 => "Nach 1 Stunde", > 24 when hours % 24 == 0 => $"Nach {hours / 24} Tagen", _ => $"Nach {hours} Stunden" };
    public static string MinutesText(int minutes) => minutes switch { 0 => "Nie", 60 => "1 Stunde", >= 60 when minutes % 60 == 0 => $"{minutes / 60} Stunden", _ => $"{minutes} Minuten" };
    public string Json() => PasswordRules.ToJson(this);
    [System.Text.Json.Serialization.JsonIgnore]
    public string Summary => !Enabled ? "Aus" : $"{DaysText(Days)}{(Hours == AtOnce ? ", sofort nach dem Ansehen" : Hours > 0 ? $", {(Hours == 1 ? "1 Stunde" : $"{Hours} Stunden")} nach dem Ansehen" : "")}";
}

public sealed class PasswordRules() : ScopedRules<PasswordRule>("passwords");
