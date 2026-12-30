using System.Text.RegularExpressions;

namespace Bastion.Server.Microsoft365;

/// <summary>
/// Hat ein Postfach ein Backup (ab 0.116.0)? Sicher weiß Bastion das nur von Microsoft 365 Backup. Von anderen Programmen sieht es, dass sie mit dem Microsoft 365 verbunden sind, aber nicht, welche Postfächer sie sichern.
/// </summary>
public static partial class M365Backups
{
    public const string Microsoft = "microsoft", App = "app", Noted = "noted", None = "none";

    [GeneratedRegex("veeam|acronis|avepoint|barracuda|datto|spanning|skykick|druva|\\bafi\\b|dropsuite|keepit|synology|active backup|hornet|altaro|nakivo|commvault|metallic|cohesity|rubrik|veritas|cloudally|\\bcove\\b|n-able|arcserve|hycu|sep sesam|mailstore|backup|datensicherung", RegexOptions.IgnoreCase)]
    private static partial Regex Known();

    /// <summary>Verbundene Backup-Programme. Ohne ein Recht auf E-Mails könnte ein Programm keine sichern.</summary>
    public static IReadOnlyList<string> Apps(M365Apps data) => [.. data.Apps.Where(a => a.Enabled && Known().IsMatch($"{a.Name} {a.Publisher}")
        && a.Access.Concat(a.Delegated).Any(r => r.StartsWith("Mail.", StringComparison.Ordinal) || r.StartsWith("full_access", StringComparison.Ordinal) || r.StartsWith("EWS.", StringComparison.Ordinal) || r is "Exchange.ManageAsApp")).Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase)];

    public static string Of(M365Mailbox box, IReadOnlyList<string> apps, string note) => box.Safe ? Microsoft : note.Length > 0 ? Noted : apps.Count > 0 ? App : None;
}
