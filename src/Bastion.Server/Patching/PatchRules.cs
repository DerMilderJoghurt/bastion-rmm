using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Patching;

/// <summary>Was mit Updates eines Schweregrads passiert.</summary>
/// <param name="Action">allow, manual oder ignore.</param>
/// <param name="Days">Nur bei allow: so viele Tage nach dem Erscheinen. null = so wie in der Kategorie eingestellt.</param>
public sealed record PatchApproval(string Action, int? Days = null);

/// <summary>Was für ein bestimmtes Update auf einem bestimmten Gerät gilt.</summary>
/// <param name="Effect">allow, manual, ignore, blocked oder none (keine Richtlinie, die etwas dazu sagt).</param>
/// <param name="From">Nur bei allow: ab dann ist es freigegeben, null = sofort.</param>
/// <param name="Block">Sperr-Regel, die entschieden hat.</param>
/// <param name="Source">Woher der Schweregrad kommt, siehe <see cref="PatchRules.SeverityOf"/>.</param>
public sealed record PatchVerdict(string Effect, string Severity, DateTimeOffset? From = null, PatchBlockEntity? Block = null, string Source = PatchRules.ByDefault)
{
    public bool Due(DateTimeOffset now) => Effect == PatchRules.Allow && (From is null || From <= now);
}

/// <summary>Regeln des Patchmanagements (ab 0.98.0). Hier wird nur gerechnet, <see cref="PatchService"/> setzt es um.</summary>
public static partial class PatchRules
{
    public const string Allow = "allow", Manual = "manual", Ignore = "ignore", Blocked = "blocked", None = "none", Pause = "pause", Paused = "paused";
    public const string Patch = "patch", Windows = "windows";
    public const string Now = "now", Timed = "timed", Policy = "policy", Time = "time";
    public const string Never = "never", Ask = "ask", Needed = "needed", NeededOff = "neededoff", Always = "always", AlwaysOff = "alwaysoff", Installed = "installed";
    public const string Other = "other", Critical = "critical";
    /// <summary>Schweregrad einer Kategorie, die niemand selbst bewertet hat.</summary>
    public const string Auto = "auto";
    public const string ByMicrosoft = "microsoft", ByCategory = "category", ByDefault = "default";
    public const string Skip = "skip", SameDay = "day", UntilNext = "next";
    public const string AtSlot = "slot", CaughtUp = "late", Booted = "boot";
    /// <summary>Ab diesem Agent gibt es Kategorien, die Übernahme der automatischen Updates und die Rückfrage vor dem Neustart.</summary>
    public const string AgentMinVersion = AgentFeatures.PatchMinVersion;

    /// <summary>Vom geringsten zum höchsten.</summary>
    public static readonly IReadOnlyList<(string Key, string Label)> Severities = [(Other, "Andere"), ("low", "Niedrig"), ("moderate", "Mäßig"), ("important", "Wichtig"), (Critical, "Kritisch")];
    public static readonly IReadOnlyList<(string Key, string Label)> Actions = [(Allow, "Erlauben"), (Manual, "Manuell"), (Ignore, "Ignorieren")];
    /// <summary>Was eine Richtlinie überhaupt tut: Bastion installiert, vorübergehend installiert niemand von selbst, oder Windows macht es selbst.</summary>
    public static readonly IReadOnlyList<(string Key, string Label)> Modes = [(Patch, "Aktiv"), (Pause, "Windows-Updates pausieren"), (Windows, "Windows macht es selbst")];
    public static readonly IReadOnlyList<string> Restarts = [Never, Ask, Needed, NeededOff, Always, AlwaysOff, Installed];
    public static readonly IReadOnlyList<(string Key, string Label)> Criteria = [("kb", "KB-Nummer"), ("id", "Update-ID"), ("title", "Titel enthält"), ("category", "Kategorie")];
    public static readonly IReadOnlyList<(string Key, string Label)> Effects = [("block", "Nicht installieren"), (Manual, "Nur von Hand"), (Allow, "Sofort erlauben")];
    /// <summary>Was passiert, wenn das Gerät zur Uhrzeit aus war.</summary>
    public static readonly IReadOnlyList<string> MissedChoices = [Skip, SameDay, UntilNext];
    /// <summary>Anlass eines Durchgangs nach Richtlinie. Zur Uhrzeit ist der Normalfall und braucht keinen Hinweis.</summary>
    public static readonly IReadOnlyList<(string Key, string Label)> Occasions = [(CaughtUp, "Nachgeholt"), (Booted, "Nach Neustart")];
    /// <summary>Anlass einer Installation für das Log des Agents, zum Beispiel „Richtlinie „Server“, nach Neustart“.</summary>
    internal static string Why(PatchRunEntity run, string? schedule)
        => run.PolicyId is null ? $"eingeplant von {run.By}" : $"Richtlinie „{run.By}“" + (run.Occasion == CaughtUp ? ", nachgeholt" : run.Occasion == Booted ? ", nach Neustart" : schedule == Now ? ", sofort" : schedule == Timed ? ", nach Zeitplan" : "");

    /// <summary>Verhalten beim Neustart, für das Log des Servers. In der Oberfläche steht es in patching.js.</summary>
    internal static string RestartName(string mode) => mode switch
    {
        Never => "Nie", Ask => "Mit Rückfrage beim Benutzer", Needed => "Bei Bedarf neu starten", NeededOff => "Bei Bedarf herunterfahren", Always => "Immer neu starten", AlwaysOff => "Immer herunterfahren", Installed => "Nach Installation neu starten", _ => mode,
    };

    /// <summary>Neustart-Verhalten mit allen Einzelheiten, fürs Protokoll.</summary>
    internal static string RestartText(PatchPolicyEntity p)
        => $"Neustart: {RestartName(p.Restart)}" + (p.Restart != Ask ? "" : (p.Postpone ? $" ({p.Asks} Mal um {p.AskEvery} Minuten verschieben" : " (ohne Verschieben") + $", Vorwarnung{(p.Warnings.Count() == 1 ? "" : "en")} {string.Join(", ", p.Warnings.OrderDescending())} Minute{(p.Warnings is [1] ? "" : "n")} vorher)");

    /// <summary>Woher die Vorgabe für die automatischen Updates kommt, für das Log des Agents.</summary>
    internal static string Why(PatchPolicyEntity? policy)
        => policy is null ? "keine aktive Richtlinie" : $"Richtlinie „{policy.Name}“" + (policy.Mode == Pause ? ", pausiert" : policy.Mode == Windows ? ", Windows macht es selbst" : IgnoresAll(policy) ? ", alles auf „Ignorieren“" : "");

    public static readonly IReadOnlyList<(string Key, string Label)> Sources = [(ByMicrosoft, "von Microsoft"), (ByCategory, "in der Kategorie festgelegt"), (ByDefault, "Standard der Kategorie, Microsoft gibt keinen an")];
    public const int LastWeek = 5;
    /// <summary>„Am zweiten Donnerstag im Monat“, so wie es im Satz steht.</summary>
    public static readonly IReadOnlyList<(string Key, string Label)> Weeks = [("1", "ersten"), ("2", "zweiten"), ("3", "dritten"), ("4", "vierten"), ("5", "letzten")];
    public static readonly IReadOnlyList<int> AskSteps = [15, 30, 60, 120, 240, 360, 480];

    public const int MaxDays = 365, MaxTimes = 4, MinGap = 120, MaxName = 100, MaxComment = 1000, MaxPriority = 1000, MaxAsks = 20, MaxWarnings = 6, MaxWarning = 240;
    /// <summary>Minuten vor dem erzwungenen Neustart, ab Werk. Der Agent nimmt dieselben, wenn nichts dabeisteht.</summary>
    public static readonly IReadOnlyList<int> Warnings = [30, 15, 5, 1];
    /// <summary>So lange nach der Uhrzeit beginnt eine Installation noch. Danach säße der Benutzer womöglich schon am Gerät.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(30);
    /// <summary>Lief Bastion zur Uhrzeit selbst nicht, holt es den Termin so lange nach.</summary>
    public static readonly TimeSpan Late = TimeSpan.FromMinutes(60);
    /// <summary>Nach einem Neustart des Geräts wartet Bastion kurz, damit alle Dienste laufen. Meldet es sich erst später, ist der Anlass vorbei.</summary>
    public static readonly TimeSpan BootWait = TimeSpan.FromMinutes(5), BootLimit = TimeSpan.FromMinutes(60);
    /// <summary>So oft in 24 Stunden installiert Bastion höchstens nach einem Neustart. Ein Gerät, das ständig neu startet, kommt sonst nicht zur Ruhe.</summary>
    public const int MaxBoots = 3;
    /// <summary>So lange wartet ein von Hand eingeplantes Update auf das Gerät.</summary>
    public static readonly TimeSpan PlanLimit = TimeSpan.FromHours(24);
    /// <summary>Später startet Bastion ein Gerät nicht mehr neu.</summary>
    public static readonly TimeSpan RestartLimit = TimeSpan.FromHours(6);

    public static string Label(IEnumerable<(string Key, string Label)> of, string? key) => of.FirstOrDefault(x => x.Key == key).Label ?? key ?? "";
    public static int Rank(string severity) => Math.Max(0, Severities.ToList().FindIndex(s => s.Key == severity));

    // ---------- Kategorien ----------

    /// <summary>
    /// Schweregrad eines Updates und woher er kommt. Eine eigene Bewertung der Kategorie geht vor, sonst zählt die von Microsoft für genau dieses Update.
    /// Viele Updates haben keine, vor allem solche ohne Bezug zur Sicherheit. Dann gilt der Standard der Kategorie.
    /// </summary>
    public static (string Severity, string Source) SeverityOf(UpdateDto u, IReadOnlyCollection<PatchCategoryEntity> categories)
    {
        if (Rated(u, categories).Where(c => c.Severity != Auto).Select(c => c.Severity).MaxBy(Rank) is { } own) return (own, ByCategory);
        if (KindOf(u, categories) is not null) return (Other, ByDefault);
        if (u.Severity?.Trim().ToLowerInvariant() is Critical or "important" or "moderate" or "low") return (u.Severity.Trim().ToLowerInvariant(), ByMicrosoft);
        return (categories.Select(c => DefaultSeverity(c.CategoryId, c.Name)).DefaultIfEmpty(Other).MaxBy(Rank)!, ByDefault);
    }

    /// <summary>Kennungen von Microsoft für Funktionsupdates und Treiber.</summary>
    public const string UpgradeId = "3689bdc8-b205-4af4-8d4a-a63924c5e9d5", DriverId = PendingUpdates.DriverId;
    /// <summary>Für alles übrige, was Windows nur zur Auswahl anbietet. Die Kennungen sind von Bastion, Windows hat für beides keine.</summary>
    public const string OptionalId = "0ba5710a-0980-4000-8000-000000000001", FirmwareId = "0ba5710a-0980-4000-8000-000000000002";

    /// <summary>
    /// Kategorien, die es von Anfang an gibt, damit man sie einstellen kann, bevor ein Gerät so etwas meldet. Für diese Updates zählt nur ihre
    /// eigene Kategorie und nie der Schweregrad von Microsoft. Ab Werk steht sie auf „Andere“, das kommt in neuen Richtlinien nur von Hand.
    /// </summary>
    public static readonly IReadOnlyList<UpdateCategoryDto> Standing =
    [
        new(UpgradeId, "Funktionsupdates", "Bringen eine neue Windows-Version, zum Beispiel 26H2.", "UpdateClassification"),
        new(DriverId, "Treiber", "Steuern die Hardware, zum Beispiel Netzwerk und Grafik.", "UpdateClassification"),
        new(FirmwareId, "Firmware & BIOS", "BIOS, UEFI und andere Firmware, die Windows so kennzeichnet.", "UpdateClassification"),
        new(OptionalId, "Optionale Updates", "Alles übrige, was Windows nur zur Auswahl anbietet: die Vorschau auf den nächsten Monat, auch für .NET Framework, und Updates außer der Reihe.", "UpdateClassification"),
    ];

    /// <summary>
    /// Kennung der eigenen Kategorie: erst Firmware, dann Treiber, dann Funktionsupdates, dann alles übrige Optionale, sonst null. Die ersten drei zählen auch dazu, wenn Windows sie nicht als optional anbietet.
    /// </summary>
    public static string? KindOf(UpdateDto u, IReadOnlyCollection<PatchCategoryEntity> categories)
    {
        var ids = (u.Categories ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Concat(categories.Select(c => c.CategoryId).OfType<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = categories.Select(c => c.Name).Append(u.Category ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Die zweite Kennung sind ganze Treibersätze.
        if (ids.Contains(DriverId) || ids.Contains("77835c8d-62a7-41f5-82ad-f28d1af1e3b1") || names.Overlaps(DriverNames) || u.DriverClass is not null) return IsFirmware(u) ? FirmwareId : DriverId;
        // Der Titel zählt zusätzlich, falls eine neue Windows-Version mit falscher Klasse kommt.
        return ids.Contains(UpgradeId) || names.Contains("Upgrades") || NewVersion().IsMatch(u.Title) ? UpgradeId : u.Optional == true ? OptionalId : null;
    }

    /// <summary>
    /// Die Klasse steht im Treiber selbst und ist in jeder Sprache gleich. Fehlt sie, zählt der Titel, ältere Treiber heißen „Hersteller - Firmware - Version“.
    /// Ist beides unklar, bleibt es ein Treiber. Firmware, die im Treiber eines Geräts steckt, kennzeichnet Windows nicht.
    /// </summary>
    private static bool IsFirmware(UpdateDto u) => u.DriverClass is { Length: > 0 } c ? c.Trim().Equals("Firmware", StringComparison.OrdinalIgnoreCase) : FirmwareTitle().IsMatch(u.Title);

    [GeneratedRegex(@"\b(firmware|bios|uefi)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FirmwareTitle();

    private static readonly string[] DriverNames = ["Drivers", "Driver Sets", "Treiber", "Treibersätze"];

    /// <summary>Ist es eine der vier Kategorien, die Bastion selbst anlegt? Ältere Agents nennen nur den Namen, den Windows ihr gibt.</summary>
    public static UpdateCategoryDto? StandingOf(string? id, string name)
        => Standing.FirstOrDefault(s => id is null ? s.Name == name || s.Id == DriverId && DriverNames.Contains(name, StringComparer.OrdinalIgnoreCase) || s.Id == UpgradeId && name.Equals("Upgrades", StringComparison.OrdinalIgnoreCase) : s.Id == id);

    /// <summary>Kategorien, deren Schweregrad und Verzögerung zählen.</summary>
    private static IReadOnlyCollection<PatchCategoryEntity> Rated(UpdateDto u, IReadOnlyCollection<PatchCategoryEntity> categories)
        => KindOf(u, categories) is { } kind ? [.. categories.Where(c => kind.Equals(c.CategoryId, StringComparison.OrdinalIgnoreCase))] : categories;

    /// <summary>„Windows 11, version 26H2“ oder „Feature update to Windows 11 …“. Monatliche Updates nennen die Version auch, beginnen aber mit dem Monat.</summary>
    [GeneratedRegex(@"^\s*(feature update to|funktionsupdate (für|auf|zu)|upgrade (to|auf) windows|windows 1\d,? version \d\dh\d|windows server \d{4}\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NewVersion();

    /// <summary>Gilt für Updates, denen Microsoft keinen Schweregrad gibt. Die Kennungen vergibt Microsoft, sie sind in jeder Sprache gleich.</summary>
    public static string DefaultSeverity(string? id, string name) => id?.ToUpperInvariant() switch
    {
        "E6CF1350-C01B-414D-A61F-263D14D133B4" => Critical,
        // Sicherheitsupdates, Virensignaturen und die monatlichen Sammelupdates
        "0FA1201D-4330-4FA8-8AE9-B877473B6441" or "E0789628-CE08-4437-BE74-2495B842F43B" or "28BC880E-0592-4CBF-8F95-C79B17911D5F" => "important",
        // „Updates“ ohne Bezug zur Sicherheit. Treiber bleiben bei „Andere“, sie machen am ehesten Ärger.
        "CD5FFD1E-E932-4E3A-BF74-18BF0B1BBD83" => "moderate",
        null => name switch
        {
            "Critical Updates" or "Wichtige Updates" => Critical,
            "Security Updates" or "Sicherheitsupdates" or "Definition Updates" or "Definitionsupdates" or "Update Rollups" or "Updaterollups" => "important",
            "Updates" => "moderate",
            _ => Other,
        },
        _ => Other,
    };

    /// <summary>Neue Kategorien aus einer Meldung. Eine, von der bisher nur der Name bekannt war, bekommt ihre Kennung dazu.</summary>
    public static List<PatchCategoryEntity> Unknown(IEnumerable<UpdateCategoryDto> reported, IReadOnlyCollection<PatchCategoryEntity> known, DateTimeOffset now)
    {
        List<PatchCategoryEntity> fresh = [];
        // Schon von einem Gerät gemeldet, bevor es die eigenen Kategorien gab: Name und Beschreibung von Bastion übernehmen, die Einstellung bleibt.
        foreach (var k in known)
            if (StandingOf(k.CategoryId, k.Name) is { } own && (k.Name != own.Name || k.Severity == Auto) && !known.Any(x => x != k && x.CategoryId == own.Id))
                (k.CategoryId, k.Name, k.Description, k.Type, k.Severity) = (own.Id, own.Name, own.Description!, own.Type!, k.Severity == Auto ? Other : k.Severity);
        foreach (var c in reported.Where(c => !string.IsNullOrWhiteSpace(c.Name)).Take(500))
        {
            var id = Guid.TryParse(c.Id, out var guid) ? guid.ToString() : null;
            var name = Clip(c.Name.Trim(), 200);
            var own = StandingOf(id, name);
            if (own is not null) (id, name) = (own.Id, own.Name);
            if (known.Concat(fresh).Any(k => id is not null && k.CategoryId == id || id is null && k.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
            if (id is not null && known.FirstOrDefault(k => k.CategoryId is null && k.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } old)
            {
                (old.CategoryId, old.Type) = (id, Clip(c.Type ?? "", 32));
                if (old.Description.Length == 0) old.Description = Clip(c.Description ?? "", 1000);
                continue;
            }
            fresh.Add(new() { Id = Guid.CreateVersion7(), CategoryId = id, Name = name, Description = Clip((own ?? c).Description?.Trim() ?? "", 1000), Type = Clip((own ?? c).Type ?? "", 32), SeenUtc = now, Severity = own is null ? Auto : Other });
        }
        return fresh;
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];

    // ---------- Richtlinien ----------

    public static Dictionary<string, PatchApproval> Approvals(PatchPolicyEntity p)
    {
        Dictionary<string, PatchApproval>? saved = null;
        try { saved = JsonSerializer.Deserialize<Dictionary<string, PatchApproval>>(p.ApprovalsJson, JsonSerializerOptions.Web); } catch (JsonException) { }
        return Severities.ToDictionary(s => s.Key, s => saved?.GetValueOrDefault(s.Key) ?? new(Manual));
    }

    /// <summary>Was die Richtlinie freigibt, fürs Protokoll, zum Beispiel „Kritisch: Erlauben, Wichtig: Erlauben nach 7 Tagen“.</summary>
    internal static string ApprovalText(PatchPolicyEntity p)
    {
        var approvals = Approvals(p);
        return string.Join(", ", Severities.Reverse().Select(s => $"{s.Label}: {Label(Actions, approvals[s.Key].Action)}" + (approvals[s.Key] is { Action: Allow, Days: > 0 and var days } ? days == 1 ? " nach 1 Tag" : $" nach {days} Tagen" : "")));
    }

    public static string ToJson(IReadOnlyDictionary<string, PatchApproval> approvals) => JsonSerializer.Serialize(approvals, JsonSerializerOptions.Web);

    /// <summary>Womit eine neue Richtlinie anfängt.</summary>
    public static PatchPolicyEntity Fresh() => new()
    {
        Name = "", Enabled = false, Mode = Patch, Schedule = Timed, Times = [120], Repeat = MaintenanceWindows.Weekly, Days = 31, MonthDay = 1, Restart = Never, Postpone = true, Asks = 3, AskEvery = 60, Warnings = [.. Warnings],
        ApprovalsJson = ToJson(new Dictionary<string, PatchApproval> { [Critical] = new(Allow), ["important"] = new(Allow), ["moderate"] = new(Allow), ["low"] = new(Allow), [Other] = new(Manual) }),
    };

    public static string? Problem(PatchPolicyEntity p)
    {
        if (string.IsNullOrWhiteSpace(p.Name)) return "Bitte einen Namen angeben.";
        if (p.Name.Length > MaxName) return $"Der Name darf höchstens {MaxName} Zeichen haben.";
        if (Math.Abs(p.Priority) > MaxPriority) return $"Die Priorität liegt zwischen -{MaxPriority} und {MaxPriority}.";
        if (!Modes.Any(m => m.Key == p.Mode)) return "Diese Einstellung gibt es nicht.";
        if (Approvals(p).Values.Any(a => !Actions.Any(x => x.Key == a.Action) || a.Days is < 0 or > MaxDays)) return $"Die Verzögerung liegt zwischen 0 und {MaxDays} Tagen.";
        if (!Restarts.Contains(p.Restart)) return "Dieses Verhalten beim Neustart gibt es nicht.";
        if (p.Restart == Ask && p.Postpone && (p.Asks is < 1 or > MaxAsks || !AskSteps.Contains(p.AskEvery))) return $"Die Zahl der Rückfragen liegt zwischen 1 und {MaxAsks}.";
        if (p.Restart == Ask && (p.Warnings.Count is < 1 or > MaxWarnings || p.Warnings.Exists(w => w is < 1 or > MaxWarning) || p.Warnings.Distinct().Count() < p.Warnings.Count))
            return $"Bitte 1 bis {MaxWarnings} verschiedene Vorwarnungen angeben, jede zwischen 1 und {MaxWarning} Minuten vor dem Neustart.";
        if (p.Schedule == Now) return p.Restart is Always or AlwaysOff ? "„Immer“ neu starten oder herunterfahren geht nur mit festen Uhrzeiten." : null;
        if (p.Schedule != Timed) return "Diesen Zeitplan gibt es nicht.";
        if (!MissedChoices.Contains(p.Missed)) return "Diese Einstellung gibt es nicht.";
        if (p.Times.Count is < 1 or > MaxTimes || p.Times.Exists(t => t is < 0 or >= 24 * 60)) return $"Bitte 1 bis {MaxTimes} gültige Uhrzeiten angeben.";
        var times = p.Times.Order().ToList();
        // Auch über Mitternacht hinweg: 23:00 und 00:30 liegen zu dicht beieinander.
        if (times.Count > 1 && times.Select((t, i) => ((times[(i + 1) % times.Count] - t) + 24 * 60) % (24 * 60)).Any(gap => gap < MinGap)) return "Zwischen zwei Uhrzeiten müssen mindestens zwei Stunden liegen.";
        return p.Repeat switch
        {
            MaintenanceWindows.Daily => null,
            MaintenanceWindows.Weekly => (p.Days & MaintenanceWindows.EveryDay) == 0 || p.Days is < 0 or > MaintenanceWindows.EveryDay ? "Bitte mindestens einen Wochentag wählen." : null,
            MaintenanceWindows.Monthly when p.MonthWeek != 0 => p.MonthWeek is < 0 or > LastWeek || !Enumerable.Range(0, 7).Any(d => p.Days == 1 << d) ? "Bitte einen Wochentag im Monat wählen." : null,
            MaintenanceWindows.Monthly => p.MonthDay is < 1 or > MaintenanceWindows.MaxMonthDay ? $"Der Tag im Monat liegt zwischen 1 und {MaintenanceWindows.MaxMonthDay}." : null,
            _ => "Diese Wiederholung gibt es nicht.",
        };
    }

    private static readonly string[] DayNames = ["Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag", "Sonntag"];
    /// <summary>Ein einzelner Tag ausgeschrieben, mehrere kurz.</summary>
    private static string DaysText(int days) => int.PopCount(days) == 1 && int.TrailingZeroCount(days) < 7 ? DayNames[int.TrailingZeroCount(days)] : MaintenanceWindows.DaysText(days);

    /// <summary>Was die Richtlinie gerade tut, in Worten: ihr Zeitplan oder warum sie nichts installiert.</summary>
    public static string Text(PatchPolicyEntity p) => p.Mode switch { Patch => ScheduleText(p), Pause => "Pausiert", _ => Label(Modes, p.Mode) };

    /// <summary>Zeitplan in Worten, zum Beispiel „Montag bis Freitag um 02:00 Uhr“.</summary>
    public static string ScheduleText(PatchPolicyEntity p)
    {
        if (p.Schedule == Now) return "Sofort, sobald ein Update freigegeben ist";
        var days = p.Repeat switch { MaintenanceWindows.Monthly when p.MonthWeek > 0 => $"Am {Label(Weeks, p.MonthWeek.ToString())} {DaysText(p.Days)} im Monat", MaintenanceWindows.Monthly => $"Am {p.MonthDay}. im Monat", MaintenanceWindows.Daily => "Täglich", _ => DaysText(p.Days) };
        return $"{days} um {string.Join(", ", p.Times.Order().Select(MaintenanceWindows.TimeText))} Uhr";
    }

    /// <summary>Was zu den Uhrzeiten dazukommt, je Punkt ein kurzer Text.</summary>
    public static IReadOnlyList<string> Extras(PatchPolicyEntity p)
        => p.Mode != Patch || p.Schedule != Timed ? [] : [.. new[] { p.AtBoot ? "Auch nach Neustart" : null, p.Missed switch { SameDay => "Holt am selben Tag nach", UntilNext => "Holt Verpasstes nach", _ => null } }.OfType<string>()];

    // ---------- Termine ----------

    /// <param name="Until">Bis dahin darf die Installation noch beginnen.</param>
    public readonly record struct Slot(DateTimeOffset Start, DateTimeOffset Until);

    private static bool InMonth(PatchPolicyEntity p, DateTime day) => p.MonthWeek switch
    {
        0 => day.Day == p.MonthDay,
        _ when (p.Days & 1 << ((int)day.DayOfWeek + 6) % 7) == 0 => false,
        LastWeek => day.AddDays(7).Month != day.Month,
        _ => (day.Day - 1) / 7 + 1 == p.MonthWeek,
    };

    /// <summary>Alle Termine von gestern an, der früheste zuerst. Holt die Richtlinie Verpasstes bis zum nächsten Termin nach, auch die davor.</summary>
    private static IEnumerable<Slot> Around(PatchPolicyEntity p, TimeZoneInfo zone, DateTimeOffset now)
    {
        if (p.Schedule != Timed) yield break;
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        var times = p.Times.Order().ToList();
        List<(DateTimeOffset At, DateTime Day)> starts = [];
        for (var i = p.Missed == UntilNext ? -35 : -1; i <= 62; i++)
        {
            var day = today.AddDays(i);
            if (p.Repeat == MaintenanceWindows.Weekly && (p.Days & 1 << ((int)day.DayOfWeek + 6) % 7) == 0 || p.Repeat == MaintenanceWindows.Monthly && !InMonth(p, day)) continue;
            starts.AddRange(times.Select(t => (ScheduleZones.ToUtc(day.AddMinutes(t), zone), day)));
        }
        for (var i = 0; i < starts.Count; i++)
        {
            var (start, day) = starts[i];
            var next = i + 1 < starts.Count ? starts[i + 1].At : start + Window;
            var midnight = ScheduleZones.ToUtc(day.AddDays(1), zone);
            yield return new(start, p.Missed switch { UntilNext => next, SameDay => next < midnight ? next : midnight, _ => start + Window });
        }
    }

    /// <summary>Der Termin, der gerade läuft.</summary>
    /// <param name="serverStart">Davor lief Bastion nicht, solche Termine holt es länger nach.</param>
    public static Slot? Current(PatchPolicyEntity p, TimeZoneInfo zone, DateTimeOffset now, DateTimeOffset serverStart)
        => Around(p, zone, now).Select(s => s.Start < serverStart && s.Until < s.Start + Late ? s with { Until = s.Start + Late } : s).Where(s => s.Start <= now && s.Until > now).Select(s => (Slot?)s).LastOrDefault();

    public static DateTimeOffset? Next(PatchPolicyEntity p, TimeZoneInfo zone, DateTimeOffset after) => Around(p, zone, after).Where(s => s.Start > after).Select(s => (DateTimeOffset?)s.Start).FirstOrDefault();

    // ---------- Entscheiden ----------

    /// <summary>Trifft die Sperr-Regel dieses Update? Für wen sie gilt, prüft der Aufrufer.</summary>
    public static bool Hits(PatchBlockEntity b, UpdateDto u, IReadOnlyCollection<PatchCategoryEntity> categories) => b.Criterion switch
    {
        "kb" => u.Kb is { Length: > 0 } kb && Kb(kb) == Kb(b.Value),
        "id" => u.Id.Equals(b.Value, StringComparison.OrdinalIgnoreCase),
        "title" => b.Value.Length > 0 && u.Title.Contains(b.Value, StringComparison.OrdinalIgnoreCase),
        "category" => categories.Any(c => c.Name.Equals(b.Value, StringComparison.OrdinalIgnoreCase)),
        _ => false,
    };

    /// <summary>„kb 5031234“, „5031234“ und „KB5031234“ sind dasselbe. null = keine KB-Nummer.</summary>
    public static string? Kb(string? text)
    {
        var digits = (text ?? "").Trim();
        if (digits.StartsWith("KB", StringComparison.OrdinalIgnoreCase)) digits = digits[2..].Trim();
        return digits.Length is >= 5 and <= 9 && digits.All(char.IsAsciiDigit) ? "KB" + digits : null;
    }

    public static string? Problem(PatchBlockEntity b) =>
        string.IsNullOrWhiteSpace(b.Name) ? "Bitte einen Namen angeben." :
        b.Name.Length > MaxName ? $"Der Name darf höchstens {MaxName} Zeichen haben." :
        !Criteria.Any(c => c.Key == b.Criterion) ? "Dieses Kriterium gibt es nicht." :
        !Effects.Any(e => e.Key == b.Effect) ? "Diese Wirkung gibt es nicht." :
        string.IsNullOrWhiteSpace(b.Value) ? "Bitte angeben, welche Updates die Regel trifft." :
        b.Criterion == "kb" && Kb(b.Value) is null ? "Bitte eine KB-Nummer wie KB5031234 angeben." :
        b.Criterion == "id" && !Guid.TryParse(b.Value, out _) ? "Bitte die Kennung des Updates angeben, so wie sie in der Liste der Updates steht." :
        b.Criterion == "title" && b.Value.Trim().Length < 3 ? "Bitte mindestens drei Zeichen aus dem Titel angeben." : null;

    /// <summary>Was für ein Update gilt. Sperr-Regeln gehen der Richtlinie vor, von mehreren gewinnt die strengste.</summary>
    /// <param name="categories">Bekannte Kategorien dieses Updates.</param>
    /// <param name="blocks">Aktive Sperr-Regeln, die für das Gerät gelten.</param>
    /// <param name="policy">Richtlinie, die am Gerät gewonnen hat.</param>
    public static PatchVerdict Decide(UpdateDto u, IReadOnlyCollection<PatchCategoryEntity> categories, IEnumerable<PatchBlockEntity> blocks, PatchPolicyEntity? policy)
    {
        var (severity, source) = SeverityOf(u, categories);
        var rule = blocks.Where(b => Hits(b, u, categories)).MinBy(b => b.Effect switch { "block" => 0, Manual => 1, _ => 2 });
        if (rule?.Effect == "block") return new(Blocked, severity, Block: rule, Source: source);
        if (policy?.Mode != Patch) return new(None, severity, Block: rule, Source: source);
        if (rule is not null) return new(rule.Effect, severity, Block: rule, Source: source);
        var approval = Approvals(policy)[severity];
        if (approval.Action != Allow) return new(approval.Action, severity, Source: source);
        var days = approval.Days ?? Rated(u, categories).Select(c => c.DelayDays).DefaultIfEmpty(0).Max();
        // Ohne Datum lässt sich nichts verzögern, das Update gilt dann als alt genug.
        return new(Allow, severity, days == 0 || u.Date is null ? null : u.Date.Value.AddDays(days), Source: source);
    }

    /// <summary>Wann ein freigegebenes Update nach Richtlinie frühestens kommt.</summary>
    public static DateTimeOffset? PlannedFor(PatchPolicyEntity p, PatchVerdict v, TimeZoneInfo zone, DateTimeOffset now)
        => v.Effect != Allow ? null : p.Schedule == Now ? v.From > now ? v.From : now : Next(p, zone, v.From > now ? v.From.Value.AddTicks(-1) : now);

    // ---------- Neustart ----------

    /// <summary>Beim Nachholen und nach einem Neustart hat gerade jemand das Gerät eingeschaltet. Dann startet es nur neu, wenn Windows es braucht, und fährt nie herunter.</summary>
    public static string Gentle(string mode) => mode is Always or AlwaysOff or NeededOff ? Needed : mode;

    /// <summary>Welcher Neustart nach einem Durchgang ansteht: restart, off, ask oder null.</summary>
    /// <param name="reboot">Braucht Windows einen? null = der Agent hat es nicht gemeldet.</param>
    public static string? RestartAfter(string mode, bool? reboot, bool installed) => mode switch
    {
        Ask when reboot == true => "ask",
        Needed when reboot == true => "restart",
        NeededOff when reboot == true => "off",
        Always => "restart",
        AlwaysOff => "off",
        Installed when installed => "restart",
        _ => null,
    };

    // ---------- Wer installiert? ----------

    /// <summary>Schaltet Bastion die automatischen Updates von Windows aus? Nur, wo eine aktive Richtlinie es verlangt, auch während sie pausiert. Wer seine Updates selbst verwaltet, etwa mit einem WSUS, bekommt keine und bleibt unberührt.</summary>
    /// <param name="released">Eine Sperr-Regel erlaubt am Gerät einzelne Updates, auch wenn die Richtlinie alles ignoriert.</param>
    public static bool Hold(PatchPolicyEntity? policy, bool released) => policy is { Enabled: true } && (policy.Mode == Pause || policy.Mode == Patch && (released || !IgnoresAll(policy)));

    /// <summary>Installiert die Richtlinie gar nichts, bekommt Windows seine alten Einstellungen zurück. „Manuell“ zählt nicht dazu: Da soll nur kommen, was jemand von Hand freigibt.</summary>
    public static bool IgnoresAll(PatchPolicyEntity policy) => Approvals(policy).Values.All(a => a.Action == Ignore);

    /// <summary>Zustand für „Update-Steuerung“: policy, paused, windows oder none, dazu der Grund.</summary>
    /// <param name="mode">Siehe <see cref="AgentHealthDto.WindowsUpdate"/>.</param>
    /// <param name="hold">Siehe <see cref="Hold"/>.</param>
    public static (string State, string Reason) Control(PatchPolicyEntity? policy, bool hold, string? mode, bool? held, bool? wsus, bool capable) => policy?.Mode switch
    {
        Pause when !capable => (Paused, $"Die Richtlinie ist pausiert. Bis zum Agent {AgentMinVersion} installiert Windows noch von selbst."),
        Pause => (Paused, "Die Richtlinie ist pausiert. Solange installiert weder Bastion noch Windows etwas von selbst."),
        Patch when hold && mode == "disabled" => (None, "Der Dienst „Windows Update“ ist am Gerät deaktiviert. Damit kann auch Bastion nichts installieren."),
        Patch when hold && !capable => (Policy, $"Bastion installiert nach der Richtlinie. Bis zum Agent {AgentMinVersion} installiert auch Windows noch von selbst."),
        Patch when hold => (Policy, "Bastion installiert nach der Richtlinie."),
        _ when mode == "disabled" => (None, "Der Dienst „Windows Update“ ist am Gerät deaktiviert."),
        // Hat Bastion sie selbst ausgeschaltet, kommt die Rücknahme gleich.
        _ when mode == "blocked" && held != true => (None, "Automatische Updates sind am Gerät ausgeschaltet, zum Beispiel per Gruppenrichtlinie."),
        _ when mode == "notify" => (Windows, "Windows sucht nur und meldet, installieren muss jemand am Gerät."),
        _ when mode == "download" => (Windows, "Windows lädt nur herunter, installieren muss jemand am Gerät."),
        Patch => (Windows, wsus == true ? "Die Richtlinie ignoriert alle Updates. Sie kommen von einem WSUS." : "Die Richtlinie ignoriert alle Updates, deshalb installiert Windows wieder selbst."),
        Windows => (Windows, wsus == true ? "Die Richtlinie überlässt es Windows. Die Updates kommen von einem WSUS." : "Die Richtlinie überlässt es Windows."),
        _ when wsus == true => (Windows, "Für das Gerät gilt keine Richtlinie, es bekommt seine Updates von einem WSUS."),
        _ => (Windows, "Für das Gerät gilt keine Richtlinie, Windows installiert selbst."),
    };

    /// <summary>Was hilft, wenn ein Gerät keine Updates bekommt.</summary>
    public static string Advice(string? mode) => mode == "disabled" ? "Schalte den Dienst am Gerät wieder ein."
        : "Weise ihm eine aktive Patch-Richtlinie zu oder schalte die automatischen Updates am Gerät wieder ein.";

    // ---------- Verlauf ----------

    /// <summary>Wer ein Update angestoßen hat: bastion, windows, defender, store, manual oder other.</summary>
    public static string Trigger(string? client, bool minor, string title)
    {
        if (string.IsNullOrWhiteSpace(client)) return minor && title.Contains("KB2267602", StringComparison.OrdinalIgnoreCase) ? "defender" : "unknown";
        if (client.StartsWith("Bastion", StringComparison.OrdinalIgnoreCase)) return "bastion";
        if (client.Contains("Defender", StringComparison.OrdinalIgnoreCase) || client.Contains("MpCmdRun", StringComparison.OrdinalIgnoreCase) || client.Contains("MoCAMP", StringComparison.OrdinalIgnoreCase)) return "defender";
        if (client.Contains("Store", StringComparison.OrdinalIgnoreCase) || client.StartsWith("Acquisition", StringComparison.OrdinalIgnoreCase)) return "store";
        if (client is "UpdateOrchestrator" or "AutomaticUpdates" or "AutomaticUpdatesWuApp" or "Update" || client.StartsWith("UpdateOrchestrator", StringComparison.OrdinalIgnoreCase) || client.StartsWith("Update;", StringComparison.OrdinalIgnoreCase)) return "windows";
        if (client.Contains("wusa", StringComparison.OrdinalIgnoreCase) || client.Contains("Windows Update Standalone", StringComparison.OrdinalIgnoreCase)) return "manual";
        return "other";
    }

    public static readonly IReadOnlyList<(string Key, string Label)> Triggers =
        [("bastion", "Bastion"), ("windows", "Windows Update"), ("defender", "Defender"), ("store", "Store"), ("manual", "Von Hand am Gerät"), ("other", "Andere Anwendung"), ("unknown", "Unbekannt")];
}
