using Bastion.Sensors;
using Bastion.Server.Checks.Server;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Microsoft365;

/// <summary>
/// Checks für ein verbundenes Microsoft 365 (ab 0.115.0). Sie werten nur aus, was Bastion zuletzt gelesen hat, und melden sich erst wieder, wenn es etwas Neues gibt.
/// An Geräten und in Check-Paketen gibt es sie nicht.
/// </summary>
public abstract class M365Sensor(string id, string area) : IServerSensor
{
    public const string Prefix = "m365-";
    public static bool Is(string? sensor) => sensor?.StartsWith(Prefix, StringComparison.Ordinal) == true;
    public const string WrongPlace = "Dieser Sensor gehört zu einem Microsoft 365 und nicht zu einem Gerät.", OnlyHere = "An einem Microsoft 365 gehen nur dessen eigene Sensoren.";

    /// <summary>Diese Checks legt Bastion beim Verbinden an, <see cref="M365AlertSensor"/> sobald es Meldungen lesen kann. Die anderen gibt es unter „Check hinzufügen“.</summary>
    public static readonly IReadOnlyList<string> Standard = ["m365-connection", "m365-mailbox", "m365-forward", "m365-admins", "m365-mfa", "m365-risk", "m365-consent", "m365-apps", "m365-licenses", "m365-domains"];

    public string Id => id;

    public async Task<SensorReading?> MeasureAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        if (await target.Db.M365Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Id == target.Id, ct) is not { } tenant) return Readings.Missing(WrongPlace);
        // Erst nachsehen, ob es etwas Neues gibt. Bei großen Kunden sind die Daten viele Megabyte.
        var row = area.Length == 0 ? null : await target.Db.M365Areas.AsNoTracking().Where(a => a.TenantId == target.Id && a.Kind == area).Select(a => new { a.AtUtc, a.Problem }).FirstOrDefaultAsync(ct);
        if (area.Length > 0 && row?.AtUtc is null) return measure.Manual || tenant.ReadUtc is not null ? row?.Problem is { } why ? Readings.Unclear(why) : Readings.Missing("Dieser Bereich ist noch nicht gelesen.") : null;
        if (row?.AtUtc is { } at)
        {
            if (!measure.Manual && measure.Last >= at) return null;
            measure.ReadUtc = at;
        }
        var json = row is null ? null : await target.Db.M365Areas.AsNoTracking().Where(a => a.TenantId == target.Id && a.Kind == area).Select(a => a.DataJson).FirstOrDefaultAsync(ct);
        return Judge(tenant, json, await ExtraAsync(target, json, ct), measure);
    }

    protected virtual Task<object?> ExtraAsync(ServerTarget target, string? json, CancellationToken ct) => Task.FromResult<object?>(null);
    protected abstract SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure);

    /// <summary>Warum es dazu nichts gibt. Liegt es an einem Recht der Anwendung, sagt das mehr als <paramref name="usual"/>.</summary>
    protected static SensorReading Refused(M365AreaData data, string right, string usual)
        => Readings.Missing(data.Lacks(right) ? $"Microsoft hat das Recht {right} noch nicht freigeschaltet. Direkt nach dem Verbinden dauert das ein paar Minuten, sonst verbinde neu." : usual);

    protected static string N(double value, string format = "0.#") => Findings.N(value, format);
    /// <summary>Tage bis dahin, abgerundet. Heute ist 0, vorbei ist kleiner als 0.</summary>
    protected static int Days(DateTimeOffset until, DateTimeOffset now) => (int)Math.Floor((until - now).TotalDays);
    protected static int Whole(ServerMeasure measure, string key, int usual) => int.TryParse(measure.Input.Text(key), out var n) && n > 0 ? n : usual;
    /// <summary>„a.de, b.de“</summary>
    protected static HashSet<string> Words(ServerMeasure measure, string key) => [.. (measure.Input.Text(key) ?? "").Split([',', ';', ' ', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(w => w.TrimStart('@').ToLowerInvariant())];

    /// <summary>Merkt sich, was es schon gibt, und meldet Neues so viele Tage lang. Beim ersten Mal ist alles bekannt.</summary>
    protected static List<(T Item, DateTimeOffset Since)> Fresh<T>(IEnumerable<T> all, Func<T, string> key, ServerMeasure measure, int days)
    {
        var seen = measure.Recall<Seen>();
        var first = seen.At is null;
        Dictionary<string, DateTimeOffset?> now = [];
        List<(T, DateTimeOffset)> fresh = [];
        foreach (var item in all)
        {
            var since = seen.Known.TryGetValue(key(item), out var known) ? known : first ? null : measure.Now;
            now[key(item)] = since;
            if (since is { } at && measure.Now - at < TimeSpan.FromDays(days)) fresh.Add((item, at));
        }
        measure.Remember(new Seen { At = measure.Now, Known = now });
        return fresh;
    }
    public sealed class Seen { public DateTimeOffset? At { get; set; } public Dictionary<string, DateTimeOffset?> Known { get; set; } = []; }

    protected static SensorReading Reading(string message, Dictionary<string, double> values, SensorStatus status = SensorStatus.Ok, string? detail = null) => new(message, values, status) { Detail = detail };
    protected static string? Lines(IEnumerable<string> lines) => string.Join('\n', lines.Take(200)) is { Length: > 0 } text ? text : null;
}

/// <summary>Kann Bastion noch lesen, und wie lange gilt die Anmeldung noch?</summary>
public sealed class M365ConnectionSensor() : M365Sensor(Key, "")
{
    public const string Key = "m365-connection";
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure)
    {
        Findings found = new(measure);
        if (tenant.Error is { } error) found.Bad(SensorStatus.Error, error);
        else if (tenant.ReadUtc is null) return Readings.Missing("Dieses Microsoft 365 ist noch nicht gelesen.");
        if (tenant.SecretUntil is { } until)
        {
            var days = until.DayNumber - DateOnly.FromDateTime(measure.Now.UtcDateTime).DayNumber;
            found.Value("days", days, days < 0 ? "Die Anmeldung von Bastion ist abgelaufen. Verbinde neu." : days == 1 ? "Die Anmeldung von Bastion gilt noch 1 Tag" : $"Die Anmeldung von Bastion gilt noch {days} Tage");
        }
        else found.Good("Verbunden");
        return found.Reading("");
    }
}

public sealed class M365MailboxSensor() : M365Sensor("m365-mailbox", M365Areas.Mailboxes)
{
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(M365Areas.Read<M365Mailboxes>(json), measure);
    internal static SensorReading Judge(M365Mailboxes data, ServerMeasure measure)
    {
        var boxes = data.Boxes.Where(b => b.Percent is not null).OrderByDescending(b => b.Percent).ToList();
        if (boxes.Count == 0) return Refused(data, M365Reader.ReportRight, data.Closed.ContainsKey(M365Reader.ReportRight) ? "Microsoft gibt die Größe der Postfächer nicht heraus." : "Microsoft nennt noch keine Größe der Postfächer. Ein neues Microsoft 365 braucht dafür bis zu zwei Tage.");
        var full = boxes.Where(b => measure.Hits("percent", b.Percent!.Value)).ToList();
        Dictionary<string, double> values = new() { ["percent"] = boxes[0].Percent!.Value, ["count"] = full.Count };
        return full.Count == 0 ? Reading($"Am vollsten: {boxes[0].Name} mit {N(boxes[0].Percent!.Value)} %", values)
            : Reading(Readings.Join([.. full.Select(b => $"{b.Name}: Postfach zu {N(b.Percent!.Value)} % voll")]), values, detail: Lines(full.Select(b => $"{b.Upn}: {N(b.Percent!.Value)} %")));
    }
}

public sealed class M365ForwardSensor() : M365Sensor("m365-forward", M365Areas.Mailboxes)
{
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(M365Areas.Read<M365Mailboxes>(json), measure);
    internal static SensorReading Judge(M365Mailboxes data, ServerMeasure measure)
    {
        var fine = Words(measure, "allowed");
        var out_ = data.Forwards.Where(f => f.External && f.Enabled && !fine.Contains(f.To.ToLowerInvariant()) && !fine.Contains(f.To[(f.To.LastIndexOf('@') + 1)..].ToLowerInvariant())).ToList();
        Dictionary<string, double> values = new() { ["count"] = out_.Count };
        if (out_.Count == 0 && data.Closed.ContainsKey(M365Reader.RuleRight)) return Refused(data, M365Reader.RuleRight, "Microsoft gibt die Regeln im Posteingang nicht heraus.");
        return out_.Count == 0 ? Reading(data.Closed.ContainsKey(M365Reader.ExchangeRight) ? "Keine Regel leitet nach außen weiter. Weiterleitungen am Postfach gibt Exchange nicht heraus." : "Keine Weiterleitung nach außen", values)
            : Reading(Readings.Join([.. out_.Select(f => $"{f.Name} leitet an {f.To} weiter")]), values, SensorStatus.Warning, Lines(out_.Select(f => $"{f.Upn} → {f.To}")));
    }
}

/// <summary>Regeln im Posteingang, die nach einem übernommenen Konto aussehen.</summary>
public sealed class M365RuleSensor() : M365Sensor(Key, M365Areas.Rules)
{
    public const string Key = "m365-rules";
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(M365Areas.Read<M365Rules>(json), measure);
    internal static SensorReading Judge(M365Rules data, ServerMeasure measure)
    {
        if (data.Closed.ContainsKey(M365Reader.RuleRight)) return Refused(data, M365Reader.RuleRight, "Microsoft gibt die Regeln im Posteingang nicht heraus.");
        var fine = Words(measure, "allowed");
        var rules = data.Rules.Where(r => r is { Enabled: true, Weight: > 0 } && !fine.Contains(r.Upn.ToLowerInvariant())).ToList();
        // Viele löschen selbst per Regel. Was schon immer da war und nur das tut, ist kein Alarm, eine neue schon.
        var fresh = Fresh(rules, r => $"{r.User}:{r.Id}", measure, Whole(measure, "days", 7)).Select(f => f.Item).ToHashSet();
        var bad = rules.Where(r => r.Weight >= 2 || fresh.Contains(r)).ToList();
        Dictionary<string, double> values = new() { ["count"] = bad.Count, ["new"] = fresh.Count };
        return bad.Count == 0 ? Reading("Keine verdächtige Regel im Posteingang", values)
            : Reading(Readings.Join([.. bad.Select(M365RuleJudge.Say)]), values, bad.Any(r => r.Weight >= 2) ? SensorStatus.Error : SensorStatus.Warning, Lines(bad.Select(r => $"{r.Upn}: {(r.Title.Length > 0 ? r.Title : "–")}{(r.To.Count > 0 ? " → " + string.Join(", ", r.To) : "")}{(r.Folder is null ? "" : $" → {r.Folder}")}")));
    }
}

/// <summary>Jemand meldet sich mit einem Notfall-Admin an. Das Konto liegt sonst unbenutzt im Tresor.</summary>
public sealed class M365EmergencySensor() : M365Sensor(Key, M365Areas.Guard)
{
    public const string Key = "m365-emergency";
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(M365Areas.Read<M365Guard>(json), M365Target.Emergency(tenant), measure);
    internal static SensorReading Judge(M365Guard data, IReadOnlyList<string> marked, ServerMeasure measure)
    {
        if (marked.Count == 0) return Readings.Missing("Kein Konto ist als Notfall-Admin markiert.");
        if (data.Closed.ContainsKey(M365Reader.SignInRight)) return Refused(data, M365Reader.SignInRight, "Anmeldungen zeigt Microsoft nur mit Entra ID P1 beim Kunden.");
        var since = measure.Now.AddHours(-Whole(measure, "hours", 24));
        var seen = data.SignIns.Where(s => s.At >= since && marked.Contains(s.User, StringComparer.OrdinalIgnoreCase)).OrderByDescending(s => s.At).ToList();
        var (good, failed) = (seen.Where(s => s.Ok).ToList(), seen.Where(s => !s.Ok).ToList());
        Dictionary<string, double> values = new() { ["count"] = good.Count, ["failed"] = failed.Count };
        if (seen.Count == 0) return Reading("Niemand hat sich mit einem Notfall-Admin angemeldet", values);
        return Reading(Readings.Join([.. good.DistinctBy(s => s.User).Select(s => $"Notfall-Admin {s.Name} hat sich angemeldet"), .. failed.DistinctBy(s => s.User).Select(s => $"Fehlgeschlagene Anmeldung mit dem Notfall-Admin {s.Name}")]), values,
            good.Count > 0 ? SensorStatus.Error : SensorStatus.Warning, Lines(seen.Select(s => string.Join(", ", new[] { $"{s.At?.UtcDateTime:yyyy-MM-dd HH:mm} UTC", s.Upn, s.App, s.Ip, s.City, s.Country, s.Error }.OfType<string>()))));
    }
}

/// <summary>Abweichungen vom Sollzustand.</summary>
public sealed class M365TargetSensor() : M365Sensor("m365-target", M365Areas.Security)
{
    protected override async Task<object?> ExtraAsync(ServerTarget target, string? json, CancellationToken ct) => await target.Db.M365Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Id == target.Id, ct) is { } t ? await M365Target.LoadAsync(target.Db, t, ct) : null;
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(extra as List<M365TargetItem> ?? [], measure);
    internal static SensorReading Judge(List<M365TargetItem> items, ServerMeasure measure)
    {
        var (bad, known) = (items.Where(i => i.State == M365Target.Bad).ToList(), items.Count(i => i.State is M365Target.Ok or M365Target.Bad));
        if (known == 0) return Readings.Missing("Dieser Bereich ist noch nicht gelesen.");
        Dictionary<string, double> values = new() { ["count"] = bad.Count, ["percent"] = Math.Round((known - bad.Count) * 100.0 / known, 1) };
        return bad.Count == 0 ? Reading($"Alles wie vorgesehen, {known} Punkte geprüft", values) : Reading(Readings.Join([.. bad.Select(i => $"Weicht ab: {i.Title}")]), values, SensorStatus.Warning, Lines(bad.Select(i => $"{i.Title}: {i.Found}")));
    }
}

/// <summary>Postfächer ohne Backup, soweit Bastion das erkennen kann.</summary>
public sealed class M365BackupSensor() : M365Sensor("m365-backup", M365Areas.Mailboxes)
{
    protected override async Task<object?> ExtraAsync(ServerTarget target, string? json, CancellationToken ct) => M365Backups.Apps(M365Areas.Read<M365Apps>(await target.Db.M365Areas.AsNoTracking().Where(a => a.TenantId == target.Id && a.Kind == M365Areas.Apps).Select(a => a.DataJson).FirstOrDefaultAsync(ct)));
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(M365Areas.Read<M365Mailboxes>(json), extra as IReadOnlyList<string> ?? [], tenant.BackupNote, measure);
    internal static SensorReading Judge(M365Mailboxes data, IReadOnlyList<string> apps, string note, ServerMeasure measure)
    {
        if (data.Boxes.Count == 0) return Refused(data, M365Reader.ReportRight, "Microsoft nennt noch keine Postfächer.");
        var open = data.Boxes.Where(b => M365Backups.Of(b, apps, note) == M365Backups.None).ToList();
        Dictionary<string, double> values = new() { ["count"] = open.Count, ["boxes"] = data.Boxes.Count };
        return open.Count == 0 ? Reading(note.Length > 0 ? $"Backup laut Eintrag: {note}" : apps.Count > 0 ? $"Ein Backup-Programm ist verbunden: {string.Join(", ", apps)}. Welche Postfächer es sichert, verrät es nicht." : "Microsoft 365 Backup sichert alle Postfächer", values)
            : Reading(open.Count == data.Boxes.Count ? "Bastion findet kein Backup für die Postfächer" : open.Count == 1 ? "1 Postfach ohne Backup" : $"{open.Count} Postfächer ohne Backup", values, SensorStatus.Warning, Lines(open.Select(b => b.Upn)));
    }
}

public sealed class M365AdminSensor() : M365Sensor("m365-admins", M365Areas.Users)
{
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(M365Areas.Read<M365Users>(json), measure);
    internal static SensorReading Judge(M365Users data, ServerMeasure measure)
    {
        var admins = data.Admins.Where(a => a.Global).DistinctBy(a => a.Id).ToList();
        if (admins.Count == 0) return Readings.Missing("Microsoft nennt keine Admin-Rollen.");
        var fresh = Fresh(admins, a => a.Id, measure, Whole(measure, "days", 7));
        Dictionary<string, double> values = new() { ["count"] = admins.Count, ["new"] = fresh.Count };
        var many = measure.Hits("count", admins.Count);
        List<string> say = [.. fresh.Select(f => $"Neuer globaler Administrator: {f.Item.Name}")];
        if (many || say.Count == 0) say.Add(admins.Count == 1 ? "1 globaler Administrator" : $"{admins.Count} globale Administratoren");
        return Reading(Readings.Join(say), values, fresh.Count > 0 ? SensorStatus.Warning : SensorStatus.Ok, Lines(admins.Select(a => a.Upn ?? a.Name)));
    }
}

public sealed class M365MfaSensor() : M365Sensor("m365-mfa", M365Areas.Security)
{
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(M365Areas.Read<M365Security>(json), measure);
    internal static SensorReading Judge(M365Security data, ServerMeasure measure)
    {
        if (data.Mfa is not { } all) return Refused(data, M365Reader.SignInRight, "Mehrfaktor je Benutzer zeigt Microsoft nur mit Entra ID P1 beim Kunden.");
        var fine = Words(measure, "allowed");
        var users = all.Where(m => m is { Enabled: true, Guest: false, Registered: false } && !fine.Contains(m.Upn.ToLowerInvariant())).ToList();
        var admins = users.Where(m => m.Admin).ToList();
        Dictionary<string, double> values = new() { ["admins"] = admins.Count, ["users"] = users.Count };
        List<string> say = [.. admins.Select(m => $"Administrator ohne Mehrfaktor: {m.Name}")];
        if (say.Count == 0 || measure.Hits("users", users.Count)) say.Add(users.Count == 0 ? "Alle haben Mehrfaktor eingerichtet" : users.Count == 1 ? "1 Benutzer ohne Mehrfaktor" : $"{users.Count} Benutzer ohne Mehrfaktor");
        return Reading(Readings.Join(say), values, admins.Count > 0 ? SensorStatus.Error : SensorStatus.Ok, Lines(users.Select(m => m.Upn)));
    }
}

public sealed class M365RiskSensor() : M365Sensor("m365-risk", M365Areas.Security)
{
    private static int Rank(string level) => level switch { "high" => 3, "medium" => 2, "low" => 1, _ => 0 };
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(M365Areas.Read<M365Security>(json), measure);
    internal static SensorReading Judge(M365Security data, ServerMeasure measure)
    {
        if (data.Risks is null && data.RiskyUsers is null) return Refused(data, M365Reader.RiskRight, "Verdächtige Anmeldungen zeigt Microsoft nur mit Entra ID P1 beim Kunden.");
        var from = Math.Max(1, Rank(measure.Input.Text("level") is { Length: > 0 } l ? l : "medium"));
        var since = measure.Now.AddDays(-Whole(measure, "days", 7));
        // Ist das Konto selbst als gefährdet geführt, zählt das. Sonst die einzelnen Funde, um die sich noch niemand gekümmert hat.
        var bad = (data.RiskyUsers ?? []).Where(u => Rank(u.Level) >= from).Select(u => (u.Name, u.Upn, u.Level))
            .Concat((data.Risks ?? []).Where(r => r.State is "atRisk" or "confirmedCompromised" && r.At >= since && Rank(r.Level) >= from).Select(r => (Name: r.User, r.Upn, r.Level)))
            .GroupBy(x => x.Upn, StringComparer.OrdinalIgnoreCase).Select(g => g.MaxBy(x => Rank(x.Level))).ToList();
        Dictionary<string, double> values = new() { ["count"] = bad.Count };
        return bad.Count == 0 ? Reading("Keine verdächtigen Anmeldungen", values)
            : Reading(Readings.Join([.. bad.Select(b => b.Level == "high" ? $"{b.Name}: Konto stark gefährdet" : $"{b.Name}: verdächtige Anmeldung")]), values, bad.Any(b => b.Level == "high") ? SensorStatus.Error : SensorStatus.Warning, Lines(bad.Select(b => b.Upn)));
    }
}

/// <summary>Offene Meldungen von Microsoft Defender.</summary>
public sealed class M365AlertSensor() : M365Sensor(Key, M365Areas.Alerts)
{
    public const string Key = "m365-alerts";
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(M365Areas.Read<M365Alerts>(json), measure);
    internal static SensorReading Judge(M365Alerts data, ServerMeasure measure)
    {
        if (data.Alerts.Count == 0 && data.Closed.ContainsKey(M365Reader.AlertRight)) return Refused(data, M365Reader.AlertRight, "Microsoft gibt die Meldungen von Defender nicht heraus. Meist gibt es beim Kunden kein Defender.");
        var from = measure.Input.Text("level") switch { "high" => 3, "low" => 1, "informational" => 0, _ => 2 };
        var open = data.Alerts.Where(a => a.Open && a.Rank >= from).OrderByDescending(a => a.Rank).ThenByDescending(a => a.At).ToList();
        Dictionary<string, double> values = new() { ["count"] = open.Count, ["high"] = open.Count(a => a.Rank == 3) };
        return open.Count == 0 ? Reading("Keine offene Meldung von Defender", values)
            : Reading(Readings.Join([.. open.Select(a => a.Who.Count > 0 ? $"{a.Title} ({a.Who[0]})" : a.Title)]), values, open[0].Rank == 3 ? SensorStatus.Error : SensorStatus.Warning, Lines(open.Select(a => $"{a.Service}: {a.Title}{(a.Who.Count > 0 ? $" ({string.Join(", ", a.Who)})" : "")}")));
    }
}

public sealed class M365ConsentSensor() : M365Sensor("m365-consent", M365Areas.Apps)
{
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(M365Areas.Read<M365Apps>(json), measure);
    internal static SensorReading Judge(M365Apps data, ServerMeasure measure)
    {
        var strong = data.Apps.Where(a => a is { Strong: true, Enabled: true }).ToList();
        var fresh = Fresh(strong, a => a.Id, measure, Whole(measure, "days", 7));
        Dictionary<string, double> values = new() { ["count"] = strong.Count, ["new"] = fresh.Count };
        return fresh.Count > 0 ? Reading(Readings.Join([.. fresh.Select(f => $"Neue App mit weitreichenden Rechten: {f.Item.Name}")]), values, SensorStatus.Warning, Lines(fresh.Select(f => $"{f.Item.Name}: {string.Join(", ", f.Item.Access)}")))
            : Reading(strong.Count == 0 ? "Keine App mit weitreichenden Rechten" : strong.Count == 1 ? "1 App mit weitreichenden Rechten, keine neue" : $"{strong.Count} Apps mit weitreichenden Rechten, keine neue", values);
    }
}

public sealed class M365AppSensor() : M365Sensor("m365-apps", M365Areas.Apps)
{
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(M365Areas.Read<M365Apps>(json), measure);
    internal static SensorReading Judge(M365Apps data, ServerMeasure measure)
    {
        var gone = measure.Now.AddDays(-Whole(measure, "forget", 30));
        // Je App zählt der Schlüssel, der am längsten gilt. Alte liegen oft noch daneben.
        var keys = data.Apps.Where(a => a.Enabled).Select(a => (a.Name, End: a.Keys.Count == 0 || a.Keys.Any(k => k.End is null) ? null : a.Keys.Max(k => k.End))).Where(a => a.End > gone).Select(a => (a.Name, Days: Days(a.End!.Value, measure.Now))).OrderBy(a => a.Days).ToList();
        if (keys.Count == 0) return Reading("Kein App-Schlüssel, der abläuft", new() { ["count"] = 0 });
        var soon = keys.Where(k => measure.Hits("days", k.Days)).ToList();
        Dictionary<string, double> values = new() { ["days"] = keys[0].Days, ["count"] = soon.Count };
        return soon.Count == 0 ? Reading($"Als Nächstes läuft der Schlüssel von {keys[0].Name} ab, in {keys[0].Days} Tagen", values)
            : Reading(Readings.Join([.. soon.Select(k => k.Days < 0 ? $"{k.Name}: App-Schlüssel abgelaufen" : k.Days == 0 ? $"{k.Name}: App-Schlüssel läuft heute ab" : k.Days == 1 ? $"{k.Name}: App-Schlüssel läuft morgen ab" : $"{k.Name}: App-Schlüssel läuft in {k.Days} Tagen ab")]), values);
    }
}

public sealed class M365LicenseSensor() : M365Sensor("m365-licenses", M365Areas.Licenses)
{
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(M365Areas.Read<M365Licenses>(json), measure);
    internal static SensorReading Judge(M365Licenses data, ServerMeasure measure)
    {
        Findings found = new(measure);
        var paid = data.Skus.Where(s => !s.Gratis).ToList();
        foreach (var s in paid.Where(s => s.Over > 0)) found.Bad(SensorStatus.Warning, $"{s.Name}: {s.Over} mehr vergeben als gekauft");
        foreach (var t in data.Terms.Where(t => !M365Skus.Free(t.Part, t.Total)))
        {
            // Bezahlte Abos verlängern sich meist von selbst, darüber sagt Microsoft hier nichts. Ein Problem ist erst, wenn das Abo nicht mehr läuft.
            var state = data.State(t);
            if (state == "grace") found.Bad(SensorStatus.Warning, $"{t.Name}: Abo abgelaufen, läuft in der Frist weiter");
            else if (state == "locked")
            {
                if (t is { Status: "Suspended", End: { } gone }) found.Bad(SensorStatus.Error, $"{t.Name}: Abo gesperrt, Microsoft löscht es am {gone.UtcDateTime:dd.MM.yyyy}");
                else found.Bad(SensorStatus.Error, $"{t.Name}: Abo gesperrt");
            }
            else if (state == "active" && t is { Trial: true, End: { } end } && Days(end, measure.Now) is >= 0 and var days && days <= Whole(measure, "trial", 14)) found.Bad(SensorStatus.Warning, days == 0 ? $"{t.Name}: Testversion endet heute" : days == 1 ? $"{t.Name}: Testversion endet morgen" : $"{t.Name}: Testversion endet in {days} Tagen");
        }
        found.Values["idle"] = data.Idle.Count;
        if (measure.Hits("idle", data.Idle.Count)) found.Bad(SensorStatus.Ok, data.Idle.Count == 1 ? "1 gesperrtes Konto mit bezahlter Lizenz" : $"{data.Idle.Count} gesperrte Konten mit bezahlter Lizenz");
        if (paid.Where(s => s.Bought > 0).Sum(s => s.Free) is var free) found.Value("free", free, free == 1 ? "1 Lizenz frei" : $"{free} Lizenzen frei");
        return found.Reading("");
    }
}

public sealed class M365HealthSensor() : M365Sensor("m365-health", M365Areas.Health)
{
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(M365Areas.Read<M365Health>(json), measure);
    internal static SensorReading Judge(M365Health data, ServerMeasure measure)
    {
        var (all, only) = (measure.Input.Text("kind") == "all", Words(measure, "services"));
        var open = data.Issues.Where(i => i.Status != "resolved" && new M365Service("", i.Status).Ok == false && (all || i.Incident) && (only.Count == 0 || only.Any(w => i.Service.Contains(w, StringComparison.OrdinalIgnoreCase)))).ToList();
        Dictionary<string, double> values = new() { ["count"] = open.Count };
        if (open.Count == 0 && data.Closed.ContainsKey(M365Reader.HealthRight)) return Refused(data, M365Reader.HealthRight, "Microsoft gibt die Störungen nicht heraus.");
        return open.Count == 0 ? Reading("Microsoft meldet keine Störung", values) : Reading(Readings.Join([.. open.Select(i => $"{i.Service}: {i.Title}")]), values, SensorStatus.Warning, Lines(open.Select(i => $"{i.Id} {i.Service}: {i.Title}")));
    }
}

public sealed class M365DomainSensor() : M365Sensor("m365-domains", M365Areas.Domains)
{
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(M365Areas.Read<M365Domains>(json), measure);
    internal static SensorReading Judge(M365Domains data, ServerMeasure measure)
    {
        var strict = measure.Input.Text("strict") == "true";
        var fine = Words(measure, "skip");
        Findings found = new(measure);
        var mail = data.Domains.Where(d => d.Mail && !fine.Contains(d.Name.ToLowerInvariant())).ToList();
        List<string> detail = [];
        foreach (var d in mail)
            foreach (var (what, dns) in new[] { ("SPF", d.Spf), ("DKIM", d.Dkim), ("DMARC", d.Dmarc) })
            {
                if (dns is null or { State: "ok" or "unknown" }) continue;
                detail.Add($"{d.Name}, {what}: {dns.Text}");
                if (dns.State == "bad" || strict) found.Bad(SensorStatus.Warning, dns.Record is null ? $"{d.Name}: {what} fehlt" : $"{d.Name}: {what} nicht in Ordnung");
            }
        foreach (var d in data.Domains.Where(d => !d.Verified && !fine.Contains(d.Name.ToLowerInvariant()))) detail.Add($"{d.Name}: noch nicht bestätigt");
        found.Values["count"] = detail.Count;
        found.Good(mail.Count == 0 ? "Keine eigene Domain für E-Mails" : mail.Count == 1 ? "1 Domain, SPF und DMARC in Ordnung" : $"{mail.Count} Domains, SPF und DMARC in Ordnung");
        found.Detail = Lines(detail);
        return found.Reading("");
    }
}

public sealed class M365ScoreSensor() : M365Sensor("m365-score", M365Areas.Security)
{
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(M365Areas.Read<M365Security>(json), measure);
    internal static SensorReading Judge(M365Security data, ServerMeasure measure)
        => data.Score is not { } s ? Refused(data, M365Reader.ScoreRight, "Microsoft nennt keine Sicherheitsbewertung.") : Reading($"Sicherheitsbewertung {N(s.Percent)} % ({N(s.Current)} von {N(s.Max)} Punkten)", new() { ["percent"] = s.Percent, ["points"] = s.Current }, detail: Lines(s.Tips.Where(t => t.Gain > 0).Take(10).Select(t => $"+{N(t.Gain)}: {t.Title}")));
}

public sealed class M365StorageSensor() : M365Sensor("m365-storage", M365Areas.Storage)
{
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(M365Areas.Read<M365Storage>(json), measure);
    internal static SensorReading Judge(M365Storage data, ServerMeasure measure)
    {
        var all = data.Drives.Where(d => d.Percent is not null).Select(d => (Name: $"OneDrive {d.Name}", Percent: d.Percent!.Value)).Concat(data.Sites.Where(s => s.Percent is not null).Select(s => (Name: $"SharePoint {s.Name}", Percent: s.Percent!.Value))).OrderByDescending(x => x.Percent).ToList();
        if (all.Count == 0) return Refused(data, M365Reader.ReportRight, "Microsoft nennt keinen belegten Speicher.");
        var full = all.Where(x => measure.Hits("percent", x.Percent)).ToList();
        Dictionary<string, double> values = new() { ["percent"] = all[0].Percent, ["count"] = full.Count };
        return full.Count == 0 ? Reading($"Am vollsten: {all[0].Name} mit {N(all[0].Percent)} %", values) : Reading(Readings.Join([.. full.Select(x => $"{x.Name}: zu {N(x.Percent)} % voll")]), values);
    }
}

public sealed class M365TeamSensor() : M365Sensor("m365-teams", M365Areas.Storage)
{
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(M365Areas.Read<M365Storage>(json), measure);
    internal static SensorReading Judge(M365Storage data, ServerMeasure measure)
    {
        var alone = data.Teams.Where(t => t.Owners is { Count: 0 }).ToList();
        return Reading(alone.Count == 0 ? "Jedes Team hat einen Besitzer" : Readings.Join([.. alone.Select(t => $"Team ohne Besitzer: {t.Name}")]), new() { ["count"] = alone.Count, ["teams"] = data.Teams.Count }, alone.Count == 0 ? SensorStatus.Ok : SensorStatus.Warning);
    }
}

public sealed class M365IntuneSensor() : M365Sensor("m365-intune", M365Areas.Devices)
{
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(M365Areas.Read<M365Devices>(json), measure);
    internal static SensorReading Judge(M365Devices data, ServerMeasure measure)
    {
        if (!data.Intune) return Refused(data, M365Reader.IntuneRight, "Hier gibt es keine Geräte aus Intune.");
        var bad = data.Devices.Where(d => d.Compliance is "noncompliant" or "error" or "conflict").ToList();
        return Reading(bad.Count == 0 ? "Alle Geräte halten die Richtlinien von Intune ein" : Readings.Join([.. bad.Select(d => $"{d.Name} hält die Richtlinien nicht ein")]), new() { ["count"] = bad.Count }, bad.Count == 0 ? SensorStatus.Ok : SensorStatus.Warning, Lines(bad.Select(d => d.User is null ? d.Name : $"{d.Name} ({d.User})")));
    }
}

public sealed class M365InactiveSensor() : M365Sensor("m365-inactive", M365Areas.Users)
{
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(M365Areas.Read<M365Users>(json), measure);
    internal static SensorReading Judge(M365Users data, ServerMeasure measure)
    {
        if (!data.SignIns) return Refused(data, M365Reader.SignInRight, "Die letzte Anmeldung zeigt Microsoft nur mit Entra ID P1 beim Kunden.");
        var days = Whole(measure, "days", 90);
        var since = measure.Now.AddDays(-days);
        // Neue Konten hatten noch keine Zeit. Ohne Lizenz ist es meist ein freigegebenes Postfach oder ein Dienst.
        var idle = data.Users.Where(u => u is { Enabled: true, Guest: false, Skus.Count: > 0 } && (u.Created is null || u.Created < since) && (u.LastSignIn is null || u.LastSignIn < since)).ToList();
        return Reading(idle.Count == 0 ? $"Alle waren in den letzten {days} Tagen angemeldet" : idle.Count == 1 ? $"1 Benutzer war seit {days} Tagen nicht angemeldet" : $"{idle.Count} Benutzer waren seit {days} Tagen nicht angemeldet", new() { ["count"] = idle.Count }, detail: Lines(idle.Select(u => u.Upn)));
    }
}

/// <summary>PCs aus Entra und Intune, auf denen kein Agent von Bastion läuft.</summary>
public sealed class M365AgentSensor() : M365Sensor("m365-agent", M365Areas.Devices)
{
    protected override async Task<object?> ExtraAsync(ServerTarget target, string? json, CancellationToken ct) => await M365Match.LoadAsync(target.Db, target.Id, ct);
    protected override SensorReading Judge(M365TenantEntity tenant, string? json, object? extra, ServerMeasure measure) => Judge(M365Areas.Read<M365Devices>(json), (M365Match)extra!, measure);
    internal static SensorReading Judge(M365Devices data, M365Match match, ServerMeasure measure)
    {
        var since = measure.Now.AddDays(-Whole(measure, "days", 30));
        var pcs = data.Devices.Where(d => d is { Pc: true, Enabled: true, Join: not "registered", Private: not true } && d.Seen >= since).ToList();
        var missing = pcs.Where(d => match.Find(d) is null).ToList();
        return Reading(missing.Count == 0 ? "Auf allen PCs läuft der Agent" : Readings.Join([.. missing.Select(d => $"{d.Name}: Agent fehlt")]), new() { ["count"] = missing.Count, ["pcs"] = pcs.Count }, missing.Count == 0 ? SensorStatus.Ok : SensorStatus.Warning, Lines(missing.Select(d => d.User is null ? d.Name : $"{d.Name} ({d.User})")));
    }
}
