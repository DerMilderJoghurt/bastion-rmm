using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Users;

/// <summary>
/// 2FA-Pflicht für alle (ab 0.76.1), ab Werk aus. Je Benutzer gilt entweder die Vorgabe, immer die Pflicht oder eine Ausnahme.
/// Aussperren kann sich damit niemand: Wer noch keinen zweiten Faktor hat, landet nach der Anmeldung auf seiner Kontoseite und richtet dort einen ein.
/// </summary>
public sealed class TwoFactorSettings
{
    private const string Key = "signin.2fa";
    /// <summary>Regeln je Benutzer, wie sie in Formularen stehen.</summary>
    public const string Global = "global", Always = "required", Never = "exempt";
    private volatile bool _required, _forNew;

    /// <summary>Wer neu angelegt wird, bekommt die Pflicht gleich mit (ab 0.89.0). Vorhandene Benutzer bleiben, wie sie sind.</summary>
    public bool ForNew => _forNew;
    /// <summary>Vorauswahl beim Anlegen eines Benutzers.</summary>
    public string NewRule => _forNew ? Always : Global;
    /// <summary>„off“, „new“ oder „all“.</summary>
    public string Mode => _required ? "all" : _forNew ? "new" : "off";

    /// <summary>Gilt die Pflicht für alle ohne Ausnahme?</summary>
    public bool Required { get => _required; internal init => _required = value; }

    public bool Applies(bool always, bool exempt) => always || (_required && !exempt);
    public bool Applies(UserEntity user) => Applies(user.RequireTwoFactor, user.TwoFactorExempt);

    public static string RuleOf(UserEntity user) => user.RequireTwoFactor ? Always : user.TwoFactorExempt ? Never : Global;
    public static string Title(string rule) => rule switch { Always => "Pflicht", Never => "Ausgenommen", _ => "Wie global" };
    /// <returns>false, wenn es diese Regel nicht gibt.</returns>
    public static bool Set(UserEntity user, string? rule)
    {
        if (rule is not (Global or Always or Never)) return false;
        (user.RequireTwoFactor, user.TwoFactorExempt) = (rule == Always, rule == Never);
        return true;
    }

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var value = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        (_required, _forNew) = (value == "1", value == "new");
    }

    public async Task SaveAsync(BastionDbContext db, string mode, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = mode switch { "all" => "1", "new" => "new", _ => "0" };
        await db.SaveChangesAsync(ct);
        (_required, _forNew) = (mode == "all", mode == "new");
    }
}
