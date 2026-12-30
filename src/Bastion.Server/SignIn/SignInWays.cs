using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Notifications;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.SignIn;

/// <summary>Welche Wege zur Anmeldung offen sind (ab 0.113.0): „Kennwort vergessen“ und ob Kennwort und Passkey überhaupt noch gelten.</summary>
public sealed class SignInWays(ProviderStore providers, Notifier notifier, IOptions<BastionOptions> options, LoginRules rules, DemoMode demo, ILogger<SignInWays> logger)
{
    /// <summary>Notausgang: <c>BASTION_PASSWORD_LOGIN=on</c> lässt die Anmeldung mit Kennwort wieder zu, egal was gespeichert ist.</summary>
    public const string Variable = "BASTION_PASSWORD_LOGIN";
    private const string Key = "signin.ways";
    public const string ClosedText = "Benutzername oder Passwort falsch. Mit Kennwort kann sich hier nur noch das Notfall-Konto anmelden, alle anderen nehmen Single Sign-on.";

    /// <param name="Reset">„Kennwort vergessen“ auf der Anmeldeseite.</param>
    /// <param name="Closed">Nur noch Single Sign-on.</param>
    /// <param name="Emergency">Dieses Konto kommt trotzdem mit Kennwort oder Passkey hinein.</param>
    public sealed record Values(bool Reset = false, bool Closed = false, Guid? Emergency = null);

    private volatile Values _current = new();
    public Values Current { get => _current; internal set => _current = value; }
    /// <summary>Notausgang ist gesetzt.</summary>
    public bool Forced { get; } = options.Value.PasswordLogin.Trim().ToLowerInvariant() is "on" or "1" or "true";
    public bool Closed => _current.Closed && !Forced && !demo.Enabled;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        try { if (await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct) is { } json) _current = JsonSerializer.Deserialize<Values>(json, JsonSerializerOptions.Web) ?? new(); }
        catch (JsonException) { }
        if (_current.Closed && Forced) logger.LogWarning("Die Anmeldung mit Kennwort ist in den Einstellungen gesperrt, {Variable}=on lässt sie trotzdem zu.", Variable);
    }

    public async Task SaveAsync(BastionDbContext db, Values values, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = JsonSerializer.Serialize(values, JsonSerializerOptions.Web);
        await db.SaveChangesAsync(ct);
        _current = values;
    }

    /// <summary>Darf dieses Konto mit Kennwort oder Passkey herein? Wer nur über einen Anbieter angelegt ist, hat kein Kennwort und kommt auch mit Passkey nicht am Anbieter vorbei.</summary>
    public bool Local(UserEntity user) => user.PasswordHash.Length > 0 && (!Closed || user.Id == _current.Emergency);

    /// <summary>Anbieter, über die sich schon jemand mit Vollzugriff angemeldet hat.</summary>
    public IEnumerable<LoginProviderEntity> Proved => providers.Active.Where(p => p.ProvedUtc is not null);

    // ---- Kennwort vergessen ----

    public string? MailChannel => notifier.Settings.Graph ? NotifyChannels.Graph : notifier.Settings.Mail ? NotifyChannels.Mail : null;
    /// <summary>Adresse für den Link in der Mail. Nie aus der Anfrage: Sonst könnte ein Fremder den Link auf seinen eigenen Server lenken.</summary>
    public string Address => options.Value.PublicUrl.Trim().TrimEnd('/') is { Length: > 0 } url ? url : rules.Current.Address;
    /// <summary>Was für „Kennwort vergessen“ noch fehlt, null = nichts.</summary>
    public string? ResetMissing => MailChannel is null ? "Dafür muss unter Benachrichtigungen E-Mail (SMTP) oder Microsoft 365 eingeschaltet sein."
        : Address.Length == 0 ? "Dafür muss BASTION_PUBLIC_URL gesetzt sein, sonst weiß Bastion nicht, wohin der Link führen soll." : null;
    public bool ResetOpen => _current.Reset && !Closed && !demo.Enabled && ResetMissing is null;
}
