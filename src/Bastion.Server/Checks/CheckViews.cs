using System.Text.Json;
using Bastion.Sensors;
using Bastion.Server.Data;
using Bastion.Server.Sensors;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Checks;

/// <summary>Was Geräteseite und Check-Pakete im Browser gemeinsam brauchen. Texte darin übersetzt <see cref="Texts"/>, Namen und Adressen bleiben, wie sie sind.</summary>
public static class CheckViews
{
    /// <summary>Beschreibung der Sensoren für Auswahl, Dialog und Einzelansicht.</summary>
    /// <param name="platform">Betriebssystem des Geräts, null = Paket.</param>
    /// <param name="cloud">true = nur die für ein Microsoft 365, false = nur die für Geräte, null = alle.</param>
    public static object Sensors(CheckService checks, string? platform, bool? cloud = false) => checks.Sensors.Active.Where(v => cloud is null || Microsoft365.M365Sensor.Is(v.Package.Manifest.Id) == cloud).Select(v => Sensor(checks, v.Package.Manifest, platform));

    public static object Sensor(CheckService checks, SensorManifest m, string? platform = null) => new
    {
        id = m.Id, title = m.Name, category = m.Category, text = m.Description, icon = m.Icon, tags = m.Tags ?? [], interval = m.IntervalSeconds, live = m.LiveSeconds, liveSettings = m.LiveSettings, subject = m.Subject, start = Start(checks.Sensors.Starts.For(m)), own = checks.Sensors.Starts.Own(m.Id) is not null, runs = platform is null || m.Runs(platform),
        fields = m.Fields.Select(f => new { key = f.Key, label = f.Label, type = f.Type, usual = f.Default, required = f.Required, min = f.Min, max = f.Max, unit = f.Unit, hint = f.Hint, placeholder = f.Placeholder, secret = f.Secret, when = f.When, choices = f.Choices?.Select(c => new { value = c.Value, label = c.Label }) }),
        server = m.Server, network = m.Network, cloud = Microsoft365.M365Sensor.Is(m.Id), values = m.Values.Select(x => new { key = x.Key, label = x.Label, unit = x.Unit, decimals = x.Decimals }),
        limits = m.Limits.Select(l => new { key = l.Key, label = l.Label, value = l.Value, level = l.Level, usual = l.Default, below = l.Below, min = l.Min, max = l.Max }),
        view = new { title = m.View.Title, main = m.View.Main, lines = m.View.Lines.Select(l => new { value = l.Value, label = l.Label }), tiles = m.View.Tiles.Select(t => new { label = t.Label, value = t.Value, of = t.Of }), more = (m.View.More ?? []).Select(c => new { title = c.Title, lines = c.Lines.Select(l => new { value = l.Value, label = l.Label }) }) },
    };

    /// <summary>Womit „Neuer Check“ beginnt.</summary>
    private static object Start(SensorStart s) => new { intervalSeconds = s.IntervalSeconds, live = s.Live, dailyAt = s.DailyAt, catchUp = s.CatchUp, settings = s.Settings, limits = s.Limits, confirm = s.Confirm, silent = s.Silent };

    /// <summary>Was im Dialog eines Checks steht.</summary>
    public static object Edit(CheckEntity c) => new { id = c.Id, sensor = c.Sensor, name = c.Name, intervalSeconds = c.IntervalSeconds, live = c.Live, dailyAt = c.DailyAt, catchUp = c.CatchUp, settings = c.Settings, limits = c.Limits, confirm = c.Confirm, enabled = c.Enabled, silent = c.Silent, branch = c.BranchId };

    /// <summary>Was der Check prüft, zum Beispiel die Adresse.</summary>
    public static string? Subject(SensorManifest? sensor, CheckEntity c) => sensor?.Subject is { } key ? c.Settings.GetValueOrDefault(key) : null;

    /// <summary>Eine Zeile der Liste.</summary>
    /// <param name="Locked">Im Paket ausgeschaltet, hier nicht einzuschalten.</param>
    /// <param name="Stale">Seit mehreren Intervallen kam nichts mehr, obwohl das Gerät verbunden ist.</param>
    /// <param name="Auto">Kommt vom Haken „Ping“ am Netzwerkgerät.</param>
    /// <param name="Reason">Bei „Ohne Alarm“: warum.</param>
    /// <param name="Alarm">Bestätigt oder zurückgestellt.</param>
    /// <param name="Alarmed">Es gibt einen offenen Alarm.</param>
    /// <param name="After">Das Gerät ist gerade gestartet, bis dahin wartet der Check.</param>
    /// <param name="Certificate">Zertifikat der Fernwartungskarte, das Bastion sich gemerkt hat.</param>
    public sealed record Line(Guid Id, string Name, string Sensor, string SensorTitle, string? Address, string Status, string? Message, DateTimeOffset? At, DateTimeOffset? Since, string? Measured, int Streak, bool Stale, int Interval, string Every, bool Enabled, bool Silent, bool Locked,
        string? Problem, object Edit, bool Auto, object? Package, object? Detached, string? Reason, bool Alarmed, AlarmHandling? Alarm, bool Live, CheckService.CertificateView? Certificate, DateTimeOffset? After = null);

    /// <param name="away">Bei einem Netzwerkgerät: Warum gerade niemand messen kann. Der letzte Stand gilt dann nicht mehr als aktuell.</param>
    /// <param name="by">Gerät, das misst. Im Live-Betrieb steht in der Zeile seine neueste Messung.</param>
    public static Line Row(CheckService checks, DeviceCheck c, CheckStateEntity? state, CheckService.AlarmFacts alarms, bool online, DateTimeOffset now, string? away = null, object? package = null, object? detached = null, Guid? by = null)
    {
        var (check, sensor) = (c.Check, checks.Sensors.Find(c.Check.Sensor));
        var idle = away is not null && c.Runs;
        var latest = check.Live && c.Runs && !idle && by is { } agent ? checks.Recent(check.Id, agent).LastOrDefault() : null;
        if (latest?.AtUtc <= state?.AtUtc) latest = null;
        var alarm = alarms.Open.GetValueOrDefault(check.Id);
        var (status, quiet) = Shown(c, state, alarm is not null, alarms.Maintenance, alarms.Closed.TryGetValue(check.Id, out var closed) ? closed : null, alarms.Behind);
        var alarmed = !idle && status is "bad" or "warn" or "unknown";
        return new(check.Id, check.Name, check.Sensor, sensor?.Name ?? check.Sensor, checks.SubjectOf(sensor, check), idle ? Unchecked : status, idle ? away : latest?.Message ?? state?.Message,
            latest?.AtUtc ?? state?.AtUtc, alarmed && alarm is not null ? alarm.StartedUtc : state is { Status: not CheckStateEntity.Pending } ? state.SinceUtc : null, idle ? Unchecked : state is null ? null : Status(state.Measured), state?.Streak ?? 0,
            // Beim ausgeschalteten Gerät ist das normal und steht schon oben auf der Seite.
            c.Runs && state is not null && online && now - state.AtUtc > TimeSpan.FromSeconds(check.IntervalSeconds * 3 + 120),
            check.IntervalSeconds, CheckService.Every(check), c.Enabled, c.Silent, !check.Enabled && c.Package is not null, c.Problem, Edit(check), check.Auto, package, detached, idle ? null : quiet, alarmed, alarmed ? AlarmHandling.Of(alarm, now) : null, check.Live, checks.CertificateOf(c), c.Waits ? c.After : null);
    }

    /// <summary>Kürzel für „Ohne Alarm“: Das letzte Ergebnis war schlecht, es gibt dazu aber keinen Alarm.</summary>
    public const string Quiet = "quiet";
    /// <summary>Kunde oder Standort ist in Einrichtung (ab 0.80.0).</summary>
    public const string Setup = "setup";
    /// <summary>Eine Wartung lässt die Checks ruhen (ab 0.97.2).</summary>
    public const string Held = "held";
    /// <summary>Das Gerät ist gerade erst gestartet (ab 0.97.2), siehe <see cref="StartDelay"/>.</summary>
    public const string Starting = "starting";
    public const string StartingReason = "Das Gerät ist gerade erst gestartet";
    /// <summary>„Warnung“ und „Kritisch“ heißt überall: Es gibt einen Alarm. Sonst steht dort „Ohne Alarm“ mit dem Grund, das Ergebnis selbst bleibt im Verlauf.</summary>
    public static (string Status, string? Reason) Shown(DeviceCheck c, CheckStateEntity? state, bool alarm, bool maintenance, DateTimeOffset? closed, string? behind = null)
    {
        if (!c.Enabled) return ("off", null);
        if (c.Setup) return (Setup, null);
        if (c.Held) return (Held, null);
        if (c.Waits) return (Starting, StartingReason);
        if (state is null || !CheckStateEntity.Problem(state.Status) || alarm && !c.Silent) return (Status(state?.Status ?? CheckStateEntity.Pending), null);
        return (Quiet, c.Silent ? "Alarm ausgeschaltet" : maintenance ? "In Wartung" : behind is not null ? behind : state is { Streak: 1, Measured: (short)SensorStatus.Unknown } ? "Einmaliger Aussetzer" : closed >= state.SinceUtc ? "Alarm geschlossen" : "Kein Alarm");
    }

    /// <summary>Das überwachende Gerät ist nicht verbunden, also weiß gerade niemand, wie es um das Netzwerkgerät steht.</summary>
    public const string Unchecked = "unchecked";
    public static string Away(string monitor, DateTimeOffset? since, TimeZoneInfo zone) => since is { } at ? $"„{monitor}“ ist seit {TimeZoneInfo.ConvertTime(at, zone).ToString("dd.MM.yyyy, HH:mm", System.Globalization.CultureInfo.InvariantCulture)} nicht verbunden" : $"„{monitor}“ ist nicht verbunden";

    /// <summary>Antwort des Geräts nach „Jetzt ausführen“ oder „Jetzt testen“.</summary>
    public static List<CheckResultDto>? Results(string? output)
    {
        try { return JsonSerializer.Deserialize<List<CheckResultDto>>(output ?? ""); }
        catch (JsonException) { return null; }
    }

    /// <summary>Kürzel für die Oberfläche.</summary>
    public static string Status(short status) => status switch { (short)SensorStatus.Ok => "ok", (short)SensorStatus.Warning => "warn", (short)SensorStatus.Error => "bad", (short)SensorStatus.NotAvailable => "na", CheckStateEntity.Pending => "pending", _ => "unknown" };

    public static string StatusText(string status) => status switch { "ok" => "OK", "warn" => "Warnung", "bad" => "Kritisch", "pending" => "Ausstehend", "na" => "Nicht verfügbar", "off" => "Deaktiviert", Quiet => "Ohne Alarm", Unchecked => "Nicht geprüft", Setup => Customers.Commissioning.Label, Held => "Pausiert", Starting => "Wartet nach Start", _ => "Unbekannt" };

    /// <param name="Before">Schon in der Sprache des Benutzers.</param>
    public sealed record Difference(string What, [property: AsIs] string Before, [property: AsIs] string After);

    public static List<Difference> Differences(CheckService checks, CheckEntity from, CheckEntity to)
        => [.. checks.Compare(from, to).Select(d => d.What == "Name" ? new Difference(d.What, d.From, d.To) : new(d.What, Texts.Say(d.From), Texts.Say(d.To)))];

    /// <summary>Kurzfassung für den Activity Feed.</summary>
    public static string Words(IReadOnlyList<(string What, string From, string To)> changes) => string.Join(", ", changes.Select(c => $"{c.What}: {c.From} → {c.To}"));

    /// <summary>Inhalt des Papierkorbs.</summary>
    public static Microsoft.AspNetCore.Mvc.JsonResult Trash(IReadOnlyList<CheckTrash.Row> rows) => new(new { ok = true, rows });

    /// <summary>Meldung nach einem Lauf von Hand.</summary>
    public static (string Text, string Status) Summary(IReadOnlyList<CheckResultDto> results)
    {
        var worst = results.Select(r => Status((short)r.Status)).OrderBy(s => s switch { "bad" => 0, "warn" => 1, "unknown" => 2, "ok" => 3, _ => 4 }).FirstOrDefault() ?? "unknown";
        if (results.Count == 1) return ($"{StatusText(worst)}: {results[0].Message}", worst);
        var counts = results.GroupBy(r => Status((short)r.Status)).OrderBy(g => g.Key switch { "bad" => 0, "warn" => 1, "unknown" => 2, "ok" => 3, _ => 4 }).Select(g => $"{g.Count()} {StatusText(g.Key)}");
        return ($"{results.Count} Checks ausgeführt: {string.Join(", ", counts)}", worst);
    }
}
