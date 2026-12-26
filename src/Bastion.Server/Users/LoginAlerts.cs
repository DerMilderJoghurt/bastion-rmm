using Bastion.Server.Notifications;

namespace Bastion.Server.Users;

/// <summary>
/// Meldet fehlgeschlagene Anmeldungen und Sperren (ab 0.89.0). Der erste Fehlversuch geht sofort hinaus, weitere sammelt Bastion und schickt sie zusammen, sobald der Abstand um ist.
/// Eine Sperre geht immer sofort.
/// </summary>
public sealed class LoginAlerts(LoginRules rules, Notifier notifier, TimeProvider time)
{
    private const int MaxLines = 10;
    private readonly Lock _gate = new();
    private readonly List<string> _waiting = [];
    private int _more;
    private DateTimeOffset _last = DateTimeOffset.MinValue;

    private static string From(string ip, string place) => place.Length > 0 ? $"{ip} ({place})" : ip;

    public void Failed(string userName, string ip, string place, string reason)
    {
        if (rules.Current.Alerts != LoginRules.AlertsAll) return;
        lock (_gate)
        {
            if (_waiting.Count < MaxLines) _waiting.Add($"{time.GetLocalNow():HH:mm} · {(userName.Length > 0 ? userName : "?")} · {From(ip, place)} · {reason}");
            else _more++;
        }
        Flush();
    }

    /// <summary>Verschickt Gesammeltes, wenn seit der letzten Nachricht genug Zeit vergangen ist.</summary>
    public void Flush()
    {
        List<string> lines;
        int more;
        lock (_gate)
        {
            if (_waiting.Count == 0 || time.GetUtcNow() - _last < TimeSpan.FromMinutes(rules.Current.AlertMinutes)) return;
            _last = time.GetUtcNow();
            (lines, more) = ([.. _waiting], _more);
            _waiting.Clear();
            _more = 0;
        }
        var n = lines.Count + more;
        if (more > 0) lines.Add($"und {more} weitere");
        notifier.Send(new("login.failed", n == 1 ? "1 fehlgeschlagene Anmeldung" : $"{n} fehlgeschlagene Anmeldungen", string.Join('\n', lines)));
    }

    public void AccountLocked(string userName, string ip, string place, string details)
    {
        if (rules.Current.Alerts != LoginRules.AlertsOff)
            notifier.Send(new("login.locked", "Konto gesperrt", $"{userName}\n{details}\n{From(ip, place)}"));
    }

    public void AddressBlocked(string address, string place, string note)
    {
        if (rules.Current.Alerts != LoginRules.AlertsOff) notifier.Send(new("access.block.auto", "Adresse gesperrt", $"{From(address, place)}\n{note}"));
    }
}
