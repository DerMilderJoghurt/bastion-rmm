using System.Text.Json;

namespace Bastion.Server.Microsoft365;

/// <summary>Die Zahlen aus einem Bereich, mit denen „Microsoft 365“ in der Seitenleiste alle Kunden vergleicht (ab 0.116.0). Was Microsoft nicht herausgibt, fehlt.</summary>
public static class M365Summary
{
    public const string Users = "users", Guests = "guests", Mfa = "mfa", MfaAdmins = "mfaAdmins", Score = "score", Used = "used", Bought = "bought", Free = "free", Idle = "idle", Full = "full", Forwards = "forwards", Alerts = "alerts", AlertsHigh = "alertsHigh", Outages = "outages";
    private static readonly string[] Areas = [M365Areas.Users, M365Areas.Security, M365Areas.Licenses, M365Areas.Mailboxes, M365Areas.Alerts, M365Areas.Health];
    /// <summary>Hat dieser Bereich Zahlen für den Vergleich?</summary>
    public static bool Has(string area) => Areas.Contains(area);

    /// <returns>null = der Bereich kommt im Vergleich nicht vor.</returns>
    public static string? Of(string area, string json, DateTimeOffset now) => Has(area) ? JsonSerializer.Serialize(Numbers(area, json, now), M365Areas.Json) : null;

    public static Dictionary<string, double> Read(string? json) => M365Areas.Read<Dictionary<string, double>>(json);

    internal static Dictionary<string, double> Numbers(string area, string json, DateTimeOffset now)
    {
        Dictionary<string, double> n = [];
        switch (area)
        {
            case M365Areas.Users:
                var users = M365Areas.Read<M365Users>(json).Users;
                (n[Users], n[Guests]) = (users.Count(u => u is { Guest: false, Enabled: true }), users.Count(u => u.Guest));
                break;
            case M365Areas.Security:
                var s = M365Areas.Read<M365Security>(json);
                if (s.Mfa?.Where(m => m is { Enabled: true, Guest: false, Registered: false }).ToList() is { } open) (n[Mfa], n[MfaAdmins]) = (open.Count, open.Count(m => m.Admin));
                if (s.Score is { } score) n[Score] = score.Percent;
                break;
            case M365Areas.Licenses:
                var l = M365Areas.Read<M365Licenses>(json);
                var paid = l.Skus.Where(x => !x.Gratis).ToList();
                (n[Used], n[Bought], n[Free], n[Idle]) = (paid.Sum(x => x.Used), paid.Sum(x => x.Bought + x.Warning), paid.Sum(x => x.Free), l.Idle.Count);
                break;
            case M365Areas.Mailboxes:
                var m = M365Areas.Read<M365Mailboxes>(json);
                if (m.Boxes.Count > 0) n[Full] = m.Boxes.Count(b => b.Percent >= 90);
                n[Forwards] = m.Forwards.Count(f => f is { External: true, Enabled: true });
                break;
            case M365Areas.Alerts when !M365Areas.Read<M365Plain>(json).Closed.ContainsKey(M365Reader.AlertRight):
                var alerts = M365Areas.Read<M365Alerts>(json).Alerts.Where(a => a.Open).ToList();
                (n[Alerts], n[AlertsHigh]) = (alerts.Count, alerts.Count(a => a.Rank == 3));
                break;
            case M365Areas.Health when !M365Areas.Read<M365Plain>(json).Closed.ContainsKey(M365Reader.HealthRight):
                n[Outages] = M365Areas.Read<M365Health>(json).Issues.Count(i => i.Incident && !new M365Service("", i.Status).Ok);
                break;
        }
        return n;
    }
}
