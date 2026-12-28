using System.Globalization;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Certificates;

/// <summary>Ab wann ein Zertifikat gelb oder rot wird (ab 0.104.0). Gilt für die Seite „Zertifikate“, den Reiter am Gerät und den Check.</summary>
/// <param name="Warn">Gelb ab so vielen Tagen vor dem Ende.</param>
/// <param name="Bad">Rot ab so vielen Tagen vor dem Ende.</param>
/// <param name="CaWarn">Gelb bei Zertifizierungsstellen, weil daran viele Geräte hängen. 0 = wie alle anderen.</param>
/// <param name="RenewOnly">Zertifikate, die sich selbst erneuern, nur melden, wenn die Erneuerung scheitert.</param>
/// <param name="Unused">Auch melden, was nachweislich niemand benutzt.</param>
public sealed record CertificateRules(int Warn = 30, int Bad = 7, int CaWarn = 60, bool RenewOnly = true, bool Unused = false)
{
    public const int Max = 365;
    public static readonly CertificateRules Default = new();

    /// <summary>Fehlertext oder null.</summary>
    public string? Error => Warn is < 1 or > Max || Bad is < 0 or > Max || CaWarn is < 0 or > Max ? $"Bitte Werte bis {Max} Tage angeben." : Bad > Warn ? "Rot darf nicht vor Gelb kommen." : null;

    /// <summary>Ganze Tage bis zum Ende, negativ = schon vorbei.</summary>
    public static int Days(CertificateDto c, DateTimeOffset now) => (int)Math.Floor((c.To - now).TotalDays);

    public CertificateStand Judge(CertificateDto c, DateTimeOffset now)
    {
        var days = Days(c, now);
        var (state, tone) = days < 0 ? ("Abgelaufen", "bad")
            : c.Renew == CertificateRenew.Failed ? ("Erneuerung gescheitert", days < Bad ? "bad" : "warn")
            : c.Renew == CertificateRenew.Auto && RenewOnly ? ("Erneuert sich selbst", "ok")
            : days < Bad ? ("Läuft bald ab", "bad")
            : days < (c.Ca == true ? Math.Max(Warn, CaWarn) : Warn) ? ("Läuft bald ab", "warn")
            : ("Gültig", "ok");
        return new(state, tone != "ok" && Idle(c) && !Unused ? "" : tone, days);
    }

    /// <summary>Nachweislich benutzt es niemand. Weiß der Agent es nicht, zählt es als benutzt, und an einer Zertifizierungsstelle hängen andere.</summary>
    public static bool Idle(CertificateDto c) => c.Uses is { Count: 0 } && c.Ca != true;
}

/// <param name="Tone">bad, warn, ok oder leer, wenn es niemanden stört.</param>
public sealed record CertificateStand(string State, string Tone, int Days)
{
    public bool Trouble => Tone is "bad" or "warn";
}

/// <summary>Die Regeln liegen im Speicher, weil jede Geräteseite sie braucht.</summary>
public sealed class CertificateSettings
{
    private const string Key = "certificates.rules";
    private volatile CertificateRules _current = new();
    public CertificateRules Current => _current;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        if (await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct) is not { } json) return;
        try { if (JsonSerializer.Deserialize<CertificateRules>(json) is { Error: null } rules) _current = rules; }
        catch (JsonException) { }
    }

    public async Task SaveAsync(BastionDbContext db, CertificateRules rules, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new() { Key = Key });
        row.Value = JsonSerializer.Serialize(rules);
        await db.SaveChangesAsync(ct);
        _current = rules;
    }

    /// <summary>Für den Activity Feed.</summary>
    public static string Describe(CertificateRules r) => string.Create(CultureInfo.InvariantCulture,
        $"Gelb ab {r.Warn} Tagen, rot ab {r.Bad} Tagen, Zertifizierungsstellen ab {r.CaWarn} Tagen, selbst erneuernde {(r.RenewOnly ? "nur bei gescheiterter Erneuerung" : "immer")}, unbenutzte {(r.Unused ? "auch" : "nicht")}");
}
