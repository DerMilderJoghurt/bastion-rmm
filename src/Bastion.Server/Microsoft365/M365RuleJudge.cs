using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bastion.Server.Microsoft365;

/// <summary>
/// Erkennt Regeln im Posteingang, wie sie Angreifer nach der Übernahme eines Kontos anlegen (ab 0.116.0): Antworten verschwinden, bevor der Benutzer sie sieht, oder alles geht nach außen.
/// Viele Benutzer löschen selbst per Regel, etwa Newsletter. Erst zusammen mit einem weiteren Merkmal ist das verdächtig.
/// </summary>
public static partial class M365RuleJudge
{
    /// <summary>Danach suchen Angreifer: Geld, Zugangsdaten und Warnungen vor ihnen selbst.</summary>
    [GeneratedRegex("invoice|rechnung|payment|zahlung|überweis|ueberweis|\\biban\\b|\\bbank|wire|transfer|payroll|gehalt|password|passwor|kennwort|\\bmfa\\b|phish|hack|spam|virus|scam|fraud|betrug|suspicious|verdächtig|security|sicherheit|docusign|sharepoint|helpdesk|undeliver|unzustell|mailer-daemon|postmaster", RegexOptions.IgnoreCase)]
    private static partial Regex Hot();
    /// <summary>Dort sieht niemand nach.</summary>
    [GeneratedRegex("rss|conversation history|unterhaltungsverlauf|aufgezeichnete unterhaltungen|sync issues|synchronisierungsprobleme|junk|spam", RegexOptions.IgnoreCase)]
    private static partial Regex Quiet();
    [GeneratedRegex("deleted items|gelöschte elemente|papierkorb|\\btrash\\b", RegexOptions.IgnoreCase)]
    private static partial Regex Bin();

    internal static IEnumerable<string> Targets(JsonElement actions, string kind) => M365Client.Items(actions, kind).Select(r => M365Client.Str(r.TryGetProperty("emailAddress", out var e) ? e : default, "address")).Where(a => a.Length > 0);

    /// <param name="folder">Name des Ordners, in den sie verschiebt. null = nicht bekannt.</param>
    /// <returns>null = harmlos.</returns>
    public static M365Rule? Judge(JsonElement rule, M365User box, string? folder, IReadOnlySet<string> domains)
    {
        if (rule.ValueKind != JsonValueKind.Object || !rule.TryGetProperty("actions", out var act) || act.ValueKind != JsonValueKind.Object) return null;
        bool Is(string key) => act.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;
        var out_ = new[] { "forwardTo", "forwardAsAttachmentTo", "redirectTo" }.SelectMany(k => Targets(act, k)).Where(a => M365Reader.External(a, domains)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var purge = Is("permanentDelete");
        var gone = purge || Is("delete") || folder is not null && Bin().IsMatch(folder);
        var moves = M365Client.Str(act, "moveToFolder").Length > 0;
        var (quiet, read) = (folder is not null && Quiet().IsMatch(folder), Is("markAsRead"));

        var title = M365Client.Str(rule, "displayName");
        var conditions = rule.TryGetProperty("conditions", out var c) && c.ValueKind == JsonValueKind.Object ? c : default;
        var set = conditions.ValueKind == JsonValueKind.Object ? conditions.EnumerateObject().Where(p => !p.Name.StartsWith('@') && p.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.False or JsonValueKind.Undefined) && !(p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() == 0)).ToList() : [];
        var words = set.Where(p => p.Value.ValueKind == JsonValueKind.Array).SelectMany(p => p.Value.EnumerateArray()).Where(v => v.ValueKind == JsonValueKind.String).Any(v => Hot().IsMatch(v.GetString()!));
        // „.“, „..“ oder „-“: So heißt keine Regel, die jemand für sich anlegt.
        var nameless = !title.Any(char.IsLetterOrDigit);
        var everything = set.Count == 0;
        var odd = words || nameless || everything;

        var weight = out_.Count > 0 && (gone || quiet || moves && read || nameless) || gone && odd || quiet && (read || odd) || moves && read && nameless ? 2 : gone || quiet || moves && read && (words || everything) ? 1 : 0;
        if (weight == 0 && out_.Count == 0) return null;
        List<string> does = [], why = [];
        if (purge) does.Add("purge"); else if (gone) does.Add("delete");
        if (moves && !gone) does.Add("hide");
        if (read) does.Add("read");
        if (out_.Count > 0) does.Add("out");
        if (everything) why.Add("everything");
        if (words) why.Add("words");
        if (nameless) why.Add("name");
        if (quiet) why.Add("folder");
        if (out_.Count > 0 && (gone || quiet || moves && read)) why.Add("away");
        return new(M365Client.Str(rule, "id"), box.Id, box.Name, box.Upn, title, rule.TryGetProperty("isEnabled", out var on) && on.ValueKind == JsonValueKind.True, weight, does, why, out_) { Folder = Last(folder) };
    }

    /// <summary>„Name:\Posteingang\Alt“ wird „Alt“.</summary>
    private static string? Last(string? folder) => folder is null ? null : folder[(folder.LastIndexOfAny(['\\', '/']) + 1)..] is { Length: > 0 } name ? name.Length > 100 ? name[..100] : name : null;

    /// <summary>Was sie tut, als kurzer Satz.</summary>
    public static string Say(M365Rule r) => r.Does.Contains("out") ? r.Does.Contains("delete") || r.Does.Contains("purge") || r.Does.Contains("hide") ? $"{r.Name}: Regel leitet nach außen und versteckt die E-Mails" : $"{r.Name}: Regel leitet nach außen"
        : r.Does.Contains("delete") || r.Does.Contains("purge") ? $"{r.Name}: Regel löscht E-Mails" : $"{r.Name}: Regel versteckt E-Mails";
}
