using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Library;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Jobs;

/// <summary>Dienst in einem Job. <paramref name="Label"/> ist nur für die Anzeige.</summary>
public sealed record JobServiceName([property: AsIs] string Name, [property: AsIs] string? Label = null);

/// <summary>Programm, das ein Job deinstalliert. Bei „windows“ zählt der Name, so wie er in der Softwareliste steht, sonst die Kennung des Pakets.</summary>
public sealed record JobProgram([property: AsIs] string Id, [property: AsIs] string Name);

/// <summary>Was ein Job tut. Je Art sind nur die passenden Angaben gefüllt.</summary>
public sealed record JobOptions
{
    /// <summary>CMD-Befehl und seine Höchstdauer in Sekunden.</summary>
    [AsIs] public string? Script { get; init; }
    public int? Seconds { get; init; }
    /// <summary>Neustart: restart oder shutdown. Dienste: restart, start oder stop.</summary>
    public string? Op { get; init; }
    /// <summary>Angemeldete Benutzer: ask, warn oder skip.</summary>
    public string? Users { get; init; }
    /// <summary>Vorwarnzeit in Minuten, 0 = sofort.</summary>
    public int? Warn { get; init; }
    /// <summary>So oft darf der Benutzer verschieben, und um wie viele Minuten.</summary>
    public int? Asks { get; init; }
    public int? AskEvery { get; init; }
    /// <summary>always, needed oder uptime (seit <see cref="Days"/> Tagen kein Neustart).</summary>
    public string? When { get; init; }
    public int? Days { get; init; }
    public bool? Force { get; init; }
    public IReadOnlyList<JobServiceName>? Services { get; init; }
    public bool? OnlyRunning { get; init; }
    /// <summary>windows, winget, brew, apt, dnf, flatpak oder snap.</summary>
    public string? Source { get; init; }
    public IReadOnlyList<JobProgram>? Programs { get; init; }
    /// <summary>Nur ältere als diese Version, null = alle.</summary>
    [AsIs] public string? Below { get; init; }
    /// <summary>null = die Geräte des Jobs wecken, sonst diese Adressen aus deren Netz.</summary>
    public IReadOnlyList<string>? Macs { get; init; }
    /// <summary>Software installieren: auch aktualisieren, was schon da ist, sonst nur, was fehlt.</summary>
    public bool? Upgrade { get; init; }
    /// <summary>system oder user (angemeldeter Benutzer), nur bei WinGet und eigenen Paketen.</summary>
    public string? RunAs { get; init; }
    public bool? Verify { get; init; }
    /// <summary>Nachricht oder Name der Wartung.</summary>
    [AsIs] public string? Title { get; init; }
    [AsIs] public string? Text { get; init; }
    public int? Hours { get; init; }
    /// <summary>Sekunden bis zum Schließen, 0 = nie.</summary>
    public int? Close { get; init; }
    public bool? Reply { get; init; }
    /// <summary>Dauer der Wartung.</summary>
    public int? Minutes { get; init; }
    /// <summary>Checks messen weiter, nur Alarme sind still.</summary>
    public bool? Quiet { get; init; }
    /// <summary>Auch Programme ohne Installation und alte Setup-Dateien suchen.</summary>
    public bool? Files { get; init; }
    /// <summary>Skript aus der Bibliothek (ab 0.111.0).</summary>
    public Guid? ScriptId { get; init; }
    /// <summary>Baustein von Bastion, siehe <see cref="Blocks.BlockCatalog"/> (ab 0.113.0).</summary>
    public string? Block { get; init; }
    /// <summary>Werte für seine Eingaben, je technischem Namen. Was fehlt, nimmt das Skript wie dort festgelegt. Kennwörter stehen als *** da und bleiben beim Speichern so, wie sie sind.</summary>
    public IReadOnlyDictionary<string, ScriptValue>? Values { get; init; }
    /// <summary>Name und Betriebssysteme des Skripts trägt Bastion selbst ein.</summary>
    [AsIs] public string? ScriptName { get; init; }
    public IReadOnlyList<string>? ScriptOs { get; init; }
    [JsonIgnore] public Guid? Runs => Block is null ? ScriptId : Blocks.BlockCatalog.Find(Block)?.Id;
}

/// <param name="Permission">Dieses Recht braucht jemand zusätzlich, um solche Jobs anzulegen, zu ändern oder auszuführen.</param>
public sealed record JobKind(string Key, string Label, string Short, string Permission);

/// <summary>Arten der Jobs.</summary>
public static class JobKinds
{
    public const string Cmd = "cmd", Power = "power", Service = "service", Uninstall = "uninstall", Wol = "wol", Notice = "notice", Script = "script", Maintenance = "maintenance", Scan = "scan", Block = "block", Install = "install";

    public static readonly IReadOnlyList<JobKind> All =
    [
        new(Script, "Skript aus der Bibliothek", "Skript", Permissions.LibraryRun),
        new(Cmd, "CMD-Befehl", "CMD-Befehl", Permissions.RemoteShell), new(Power, "Neustarten oder herunterfahren", "Neustarten", Permissions.Any.DevicesPower), new(Service, "Dienste steuern", "Dienste", Permissions.Any.ServicesControl),
        new(Install, "Software installieren", "Installation", Permissions.SoftwareInstallNew),
        new(Uninstall, "Software deinstallieren", "Deinstallation", Permissions.SoftwareUninstall), new(Wol, "Wake-on-LAN", "Wake-on-LAN", Permissions.DevicesPowerWake), new(Notice, "Nachricht an Benutzer", "Nachricht", Permissions.DevicesMessageMany),
        new(Maintenance, "Wartungsmodus setzen", "Wartungsmodus", Permissions.DevicesMaintenanceSwitch), new(Scan, "Schwachstellen-Scan", "Schwachstellen-Scan", Permissions.VulnerabilitiesManageScan),
        new(Block, "Fertige Aktion von Bastion", "Aktion", Permissions.Any.Blocks),
    ];
    public static bool IsScript(string? kind) => kind is Script or Block;

    public static JobKind? Find(string? key) => All.FirstOrDefault(k => k.Key == key);

    /// <summary>Das Recht für genau diesen Job: Wer Dienste nur starten darf, legt keinen Job an, der sie beendet (ab 0.107.0). null = diese Art gibt es nicht.</summary>
    public static string? RightOf(JobEntity j) => Find(j.Kind) is not { } kind ? null : (kind.Key, JobRules.Options(j).Op) switch
    {
        (Block, _) => Blocks.BlockCatalog.Find(JobRules.Options(j).Block)?.Right ?? kind.Permission,
        (Power, JobRules.Shutdown) => Permissions.DevicesPowerShutdown,
        (Power, _) => Permissions.DevicesPowerRestart,
        (Service, JobRules.Start) => Permissions.ServicesControlStart,
        (Service, JobRules.Stop) => Permissions.ServicesControlStop,
        (Service, _) => Permissions.ServicesControlRestart,
        _ => kind.Permission,
    };
}

/// <summary>Regeln der Jobs (ab 0.100.0). Hier wird nur gerechnet und geprüft, <see cref="JobService"/> führt sie aus.</summary>
public static class JobRules
{
    public const string Restart = "restart", Shutdown = "shutdown", Start = "start", Stop = "stop";
    public const string Ask = "ask", Warn = "warn", Skip = "skip";
    public const string Always = "always", Needed = "needed", Uptime = "uptime";
    public const string SecurePoint = "point", SecureSnapshot = "snapshot";
    public static readonly IReadOnlyList<(string Key, string Label)> Secures = [("", "Nein"), (SecurePoint, "Wiederherstellungspunkt von Windows"), (SecureSnapshot, "Snapshot der virtuellen Maschine")];
    public const string NoAlarm = "none", Warning = "warn", Critical = "bad";
    public const string Windows = "windows";
    public const int MaxName = 100, MaxDescription = 1000, MaxServices = 50, MaxPrograms = 50, MaxMacs = 50, MaxDevices = 2000, MaxMessage = 1000, MaxMaintenance = 31 * JobPlan.Day, MaxWarn = JobPlan.Day, MaxAsks = 3;
    /// <summary>Geräteausgabe je Lauf, mehr hebt Bastion nicht auf.</summary>
    public const int MaxOutput = 20_000;
    /// <summary>„Einmal je Gerät“: So oft versucht Bastion es, jeweils einen Tag später.</summary>
    public const int MaxDeviceTries = 5;

    public static readonly IReadOnlyList<(string Key, string Label)> Alarms = [(NoAlarm, "Nein"), (Warning, "Als Warnung"), (Critical, "Als kritisch")];
    public static readonly IReadOnlyList<(string Key, string Label)> States =
    [
        (JobRunEntity.Failed, "Fehlgeschlagen"), (JobRunEntity.Warning, "Warnung"), (JobRunEntity.Running, "Läuft"), (JobRunEntity.Waiting, "Wartet auf Gerät"), (JobRunEntity.Ok, "Erfolgreich"),
        (JobRunEntity.Expired, "Verfallen"), (JobRunEntity.Cancelled, "Abgebrochen"), (JobRunEntity.Skipped, "Übersprungen"),
    ];
    public static readonly IReadOnlyList<(string Key, string Label)> Occasions =
        [(JobRunEntity.BySlot, "Zeitplan"), (JobRunEntity.ByBoot, "Systemstart"), (JobRunEntity.ByHand, "Von Hand"), (JobRunEntity.ByDevice, "Einmal je Gerät"), (JobRunEntity.ByRetry, "Neuer Versuch")];
    /// <summary>Fertige CMD-Befehle für das Formular. Ändern kann man sie danach trotzdem.</summary>
    public static readonly IReadOnlyList<(string Label, string Script, int Seconds)> Templates =
    [
        ("DNS-Cache leeren", "ipconfig /flushdns", 60), ("IP-Adresse erneuern", "ipconfig /renew", 120), ("Gruppenrichtlinien aktualisieren", "gpupdate /force /wait:120", 300), ("Systemdateien prüfen", "sfc /scannow", 3600),
    ];
    public static readonly IReadOnlyList<(string Key, string Label)> Sources = [(Windows, "Installierte Programme (Windows)"), ("winget", "WinGet"), ("brew", "Homebrew"), ("apt", "APT"), ("dnf", "DNF"), ("flatpak", "Flathub"), ("snap", "Snap"), (OwnPackaging.Manager, "Eigene Pakete")];

    public static string Label(IEnumerable<(string Key, string Label)> of, string? key) => of.FirstOrDefault(x => x.Key == key).Label ?? key ?? "";
    /// <summary>„Neustarten“ oder „Herunterfahren“, je nachdem, was der Job tut.</summary>
    public static string KindText(JobEntity j) => j.Kind == JobKinds.Power && Options(j).Op == Shutdown ? "Herunterfahren" : j.Kind == JobKinds.Block && Blocks.BlockCatalog.Find(Options(j).Block) is { } b ? b.Label : JobKinds.Find(j.Kind)?.Short ?? j.Kind;

    // ---------- Angaben ----------

    private static readonly JsonSerializerOptions Compact = new(JsonSerializerOptions.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public static string ToJson(JobOptions o) => JsonSerializer.Serialize(o, Compact);

    public static JobOptions Options(JobEntity j)
    {
        try { return JsonSerializer.Deserialize<JobOptions>(j.OptionsJson, JsonSerializerOptions.Web) ?? new(); }
        catch (JsonException) { return new(); }
    }

    public static bool OnlyOne(JobEntity j) => j.Rules.Count == 0 && j.Devices.Count == 1;
    /// <summary>Steht der Job im Reiter „Einzelne Geräte“ (ab 0.106.0)? Dort bleibt er auch, wenn es sein Gerät nicht mehr gibt.</summary>
    public static bool ForOne(JobEntity j) => j.Rules.Count == 0 && j.Devices.Count < 2;

    /// <summary>Behält nur, was zur Art gehört, und ergänzt, was fehlt.</summary>
    public static JobOptions Clean(string kind, JobOptions o) => kind switch
    {
        JobKinds.Cmd => new() { Script = CleanText.Of(o.Script ?? "")!.ReplaceLineEndings("\n").Trim('\n', ' ', '\t'), Seconds = o.Seconds ?? 300 },
        JobKinds.Power => new()
        {
            Op = o.Op ?? Restart, Users = o.Users ?? Ask, Warn = o.Warn ?? 5, When = o.When ?? Always, Days = o.When == Uptime ? o.Days ?? 7 : null, Force = o.Force ?? false,
            Asks = (o.Users ?? Ask) == Ask ? o.Asks ?? 3 : null, AskEvery = (o.Users ?? Ask) == Ask ? o.AskEvery ?? 60 : null,
        },
        JobKinds.Service => new()
        {
            Op = o.Op ?? Restart, OnlyRunning = (o.Op ?? Restart) == Restart ? o.OnlyRunning ?? true : null,
            Services = [.. (o.Services ?? []).Select(s => new JobServiceName(Trim(s.Name), Trim(s.Label) is { Length: > 0 } l ? l : null)).Where(s => s.Name.Length > 0).DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase)],
        },
        JobKinds.Uninstall => new()
        {
            Source = o.Source ?? Windows, Below = Trim(o.Below) is { Length: > 0 } b ? b : null,
            Programs = [.. (o.Programs ?? []).Select(p => new JobProgram(PackageId(o.Source, Trim(p.Id)), Trim(p.Name) is { Length: > 0 } n ? n : Trim(p.Id))).Where(p => p.Id.Length > 0).DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase)],
        },
        JobKinds.Wol => new() { Macs = o.Macs?.Select(Mac).Where(m => m is not null).Select(m => m!).Distinct().ToList() is { Count: > 0 } macs ? macs : null, Verify = o.Macs is { Count: > 0 } ? null : o.Verify ?? true },
        JobKinds.Notice => new() { Title = Trim(o.Title), Text = CleanText.Of(o.Text ?? "")!.ReplaceLineEndings("\n").Trim(), Hours = o.Hours ?? 24, Close = o.Close ?? 0, Reply = o.Reply ?? true },
        JobKinds.Maintenance => new() { Title = Trim(o.Title), Minutes = o.Minutes ?? 240, Quiet = o.Quiet ?? true },
        JobKinds.Scan => new() { Files = o.Files ?? false },
        JobKinds.Script => new() { ScriptId = o.ScriptId, Values = o.Values is { Count: > 0 } ? o.Values : null },
        JobKinds.Install => new()
        {
            Source = o.Source ?? "winget", Upgrade = o.Upgrade ?? false, RunAs = o.RunAs == Packages.PackageRules.User ? o.RunAs : Packages.PackageRules.System,
            Programs = [.. (o.Programs ?? []).Select(p => new JobProgram(PackageId(o.Source ?? "winget", Trim(p.Id)), Trim(p.Name) is { Length: > 0 } n ? n : Trim(p.Id))).Where(p => p.Id.Length > 0).DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase)],
        },
        JobKinds.Block => new() { Block = o.Block, Values = o.Values is { Count: > 0 } ? o.Values : null },
        _ => new(),
    };

    /// <summary>Über die API kommt die Kennung oft ohne ihre Quelle, also „curl“ statt „apt:curl“.</summary>
    private static string PackageId(string? source, string id) => source is null or Windows || id.Length == 0 || id.Contains(':') ? id : $"{source}:{id}";

    private static string Trim(string? s) => CleanText.Of(s ?? "")!.Trim();

    /// <summary>„00:11:22:AA:BB:CC“ aus jeder üblichen Schreibweise, null = keine Adresse.</summary>
    public static string? Mac(string? text)
    {
        var hex = new string([.. (text ?? "").Where(c => c is not (':' or '-' or '.' or ' '))]).ToUpperInvariant();
        return hex.Length == 12 && hex.All(char.IsAsciiHexDigit) ? string.Join(':', hex.Chunk(2).Select(c => new string(c))) : null;
    }

    // ---------- Prüfen ----------

    public const string NoTarget = "Bitte mindestens eine Zuweisung oder ein Gerät wählen.";
    public static string? Problem(JobEntity j)
    {
        if (string.IsNullOrWhiteSpace(j.Name)) return "Bitte einen Namen angeben.";
        if (j.Name.Length > MaxName) return $"Der Name darf höchstens {MaxName} Zeichen haben.";
        if (j.Description.Length > MaxDescription) return $"Die Beschreibung darf höchstens {MaxDescription} Zeichen haben.";
        if (JobKinds.Find(j.Kind) is null) return "Diese Art gibt es nicht.";
        // Aus der Community kommt ein Job ohne Ziel und ausgeschaltet.
        if (j.Enabled && j.Rules.Count == 0 && j.Devices.Count == 0) return NoTarget;
        if (j.Devices.Count > MaxDevices) return $"Ein Job fasst höchstens {MaxDevices} einzelne Geräte. Nimm dafür eine Zuweisung.";
        if (j.Alarm is not (NoAlarm or Warning or Critical) || j.WarnAlarm is not (NoAlarm or Warning or Critical)) return "Diesen Alarm gibt es nicht.";
        if (j.RetryMinutes is not (0 or >= 5 and <= JobPlan.Day)) return "Der neue Versuch geht zwischen 5 Minuten und 24 Stunden.";
        if (OptionsProblem(j.Kind, Options(j)) is { } problem) return problem;
        if (JobPlan.Problem(j) is { } plan) return plan;
        if (!JobHolidays.Modes.Any(m => m.Key == j.Holidays) || j.Secure is not ("" or SecurePoint or SecureSnapshot)) return "Diese Einstellung gibt es nicht.";
        if (JobWaves.Of(j)?.Problem() is { } waves) return waves;
        if (j.Secure.Length > 0 && j.Kind is JobKinds.Wol or JobKinds.Notice or JobKinds.Maintenance or JobKinds.Scan) return "Bei dieser Art gibt es nichts abzusichern.";
        if (j.Kind == JobKinds.Power && j.AtBoot) return "Neustarten oder Herunterfahren geht nicht „beim Systemstart“, das Gerät käme nie zur Ruhe.";
        if (j.Kind == JobKinds.Power && j.Schedule == JobPlan.Every && j is { FromBoot: true, Every: < 60 }) return "Ab Systemstart braucht ein Neustart mindestens eine Stunde Abstand.";
        return null;
    }

    private static string? OptionsProblem(string kind, JobOptions o)
    {
        switch (kind)
        {
            case JobKinds.Cmd:
                if (o.Script is null or { Length: 0 or > ScriptResultDto.MaxScript }) return $"Der Befehl braucht 1 bis {ScriptResultDto.MaxScript} Zeichen.";
                return o.Seconds is not (>= 10 and <= ScriptResultDto.MaxSeconds) ? "Die Höchstdauer liegt zwischen 10 Sekunden und 1 Stunde." : null;
            case JobKinds.Script: return o.ScriptId is null ? "Bitte ein Skript wählen." : null;
            case JobKinds.Install:
                if (o.Programs is not { Count: > 0 }) return "Bitte mindestens ein Programm wählen.";
                if (o.Programs.Count > MaxPrograms) return $"Ein Job fasst höchstens {MaxPrograms} Programme.";
                return o.Programs.FirstOrDefault(p => p.Id.Length > 300 || !Packages.PackageRules.ValidId(p.Id)) is { } none ? $"„{none.Name}“ ist kein Paket dieser Quelle." : null;
            case JobKinds.Block: return Blocks.BlockCatalog.Find(o.Block) is null ? "Bitte wählen, was passieren soll." : null;
            case JobKinds.Power:
                if (o.Op is not (Restart or Shutdown) || o.Users is not (Ask or Warn or Skip) || o.When is not (Always or Needed or Uptime)) return "Diese Einstellung gibt es nicht.";
                if (o.Warn is not (>= 0 and <= MaxWarn)) return "Die Vorwarnzeit darf höchstens 24 Stunden sein.";
                if (o.Users == Ask && (o.Asks is not (>= 0 and <= MaxAsks) || o.AskEvery is not (>= 5 and <= JobPlan.Day))) return "Verschieben geht bis zu 3 Mal, jeweils 5 Minuten bis 24 Stunden.";
                return o.When == Uptime && o.Days is not (>= 1 and <= 365) ? "Bitte 1 bis 365 Tage angeben." : null;
            case JobKinds.Service:
                if (o.Op is not (Restart or Start or Stop)) return "Diese Einstellung gibt es nicht.";
                if (o.Services is not { Count: > 0 }) return "Bitte mindestens einen Dienst wählen.";
                if (o.Services.Count > MaxServices) return $"Ein Job fasst höchstens {MaxServices} Dienste.";
                return o.Services.Any(s => s.Name.Length > 256 || s.Name.Any(char.IsControl)) ? "Der Name eines Dienstes ist ungültig." : null;
            case JobKinds.Uninstall:
                if (!Sources.Any(s => s.Key == o.Source)) return "Diese Quelle gibt es nicht.";
                if (o.Programs is not { Count: > 0 }) return "Bitte mindestens ein Programm wählen.";
                if (o.Programs.Count > MaxPrograms) return $"Ein Job fasst höchstens {MaxPrograms} Programme.";
                if (o.Programs.FirstOrDefault(p => p.Id.Length > 300 || o.Source != Windows && !Packages.PackageRules.ValidId(p.Id)) is { } wrong) return $"„{wrong.Name}“ ist kein Paket dieser Quelle.";
                return o.Below is { } below && !below.Any(char.IsAsciiDigit) ? "Bitte eine Version angeben, zum Beispiel 12.4." : null;
            case JobKinds.Wol: return o.Macs?.Count > MaxMacs ? $"Ein Job fasst höchstens {MaxMacs} MAC-Adressen." : null;
            case JobKinds.Notice:
                if (o.Text is null or { Length: 0 or > MaxMessage }) return $"Die Nachricht braucht 1 bis {MaxMessage} Zeichen.";
                if (o.Title?.Length > 100) return "Der Titel darf höchstens 100 Zeichen haben.";
                return o.Hours is not (>= 1 and <= 168) || o.Close is not (>= 0 and <= 86400) ? "Diese Einstellung gibt es nicht." : null;
            case JobKinds.Maintenance:
                if (o.Title is null or { Length: 0 or > 100 }) return "Bitte einen Namen für die Wartung angeben, höchstens 100 Zeichen.";
                return o.Minutes is not (>= 5 and <= MaxMaintenance) ? "Eine Wartung dauert 5 Minuten bis 31 Tage." : null;
            default: return null;
        }
    }

    // ---------- Geräte ----------

    /// <summary>Passt diese Art zu diesem Gerät? null = ja, sonst steht der Grund da. Solche Geräte zählt der Job nicht mit.</summary>
    public static string? Unfit(JobEntity j, JobOptions o, string platform) => j.Kind switch
    {
        JobKinds.Cmd when platform != Windows => "CMD-Befehle laufen nur unter Windows.",
        JobKinds.Script when o.ScriptOs is { } os && !os.Contains(platform) => "Das Skript ist nicht für dieses Betriebssystem gedacht.",
        JobKinds.Block when Blocks.BlockCatalog.Find(o.Block) is { } b && !b.Platforms.Contains(platform) => $"„{b.Label}“ gibt es für dieses Betriebssystem nicht.",
        JobKinds.Install when o.Source is Packages.SoftwareSets.Key => null,
        JobKinds.Install when o.Source is "brew" && platform != "macos" => "Homebrew gibt es nur auf dem Mac.",
        JobKinds.Install when o.Source is "apt" or "dnf" or "flatpak" or "snap" && platform != "linux" => "Diese Pakete gibt es nur unter Linux.",
        JobKinds.Install when o.Source is not ("brew" or "apt" or "dnf" or "flatpak" or "snap") && platform != Windows => "Dieses Programm gibt es nur unter Windows.",
        JobKinds.Uninstall when o.Source is Windows or "winget" or OwnPackaging.Manager && platform != Windows => "Dieses Programm gibt es nur unter Windows.",
        JobKinds.Uninstall when o.Source == "brew" && platform != "macos" => "Homebrew gibt es nur auf dem Mac.",
        JobKinds.Uninstall when o.Source is "apt" or "dnf" or "flatpak" or "snap" && platform != "linux" => "Diese Pakete gibt es nur unter Linux.",
        _ => null,
    };

    /// <summary>Ausführen, nur nachsehen oder zurückstellen.</summary>
    public static string? Mode(JobOptions o) => o.Values?.GetValueOrDefault(Blocks.BlockModes.Input) is { Mode: ScriptValue.Fixed } v ? v.Value : null;
    /// <summary>Greift der Job spürbar ein? Dann fragt die Oberfläche vorher nach.</summary>
    public static bool Disturbs(JobEntity j) => Options(j) is var o && j.Kind switch
    {
        JobKinds.Power or JobKinds.Uninstall or JobKinds.Cmd => true,
        JobKinds.Service => o.Op != Start,
        JobKinds.Block => Blocks.BlockCatalog.Find(o.Block) is { Disturbs: true } && Mode(o) != Blocks.BlockModes.Check,
        _ => false,
    };

    /// <summary>Was der Job tut, in einem Satz für die Übersicht und das Protokoll.</summary>
    public static string What(JobEntity j)
    {
        var o = Options(j);
        return j.Kind switch
        {
            JobKinds.Cmd => "Führt einen CMD-Befehl aus",
            JobKinds.Script => $"Führt das Skript „{o.ScriptName}“ aus",
            JobKinds.Block => Blocks.BlockCatalog.Find(o.Block) is { } b ? b.Label + (Mode(o) is { } mode and not Blocks.BlockModes.Apply ? $", {Label(Blocks.BlockModes.All, mode)}" : "") : "Diese Aktion gibt es nicht mehr",
            JobKinds.Power => (o.Op == Shutdown ? "Fährt das Gerät herunter" : "Startet das Gerät neu") + (o.When == Needed ? ", wenn ein Neustart nötig ist" : o.When == Uptime ? $", wenn es seit {o.Days} Tagen keinen Neustart gab" : ""),
            JobKinds.Service => $"{(o.Op switch { Start => "Startet", Stop => "Beendet", _ => "Startet neu" })}: {string.Join(", ", (o.Services ?? []).Select(s => s.Label ?? s.Name))}",
            JobKinds.Install => $"Installiert: {string.Join(", ", (o.Programs ?? []).Select(p => p.Name))}",
            JobKinds.Uninstall => $"Deinstalliert: {string.Join(", ", (o.Programs ?? []).Select(p => p.Name))}",
            JobKinds.Wol => o.Macs is { Count: > 0 } macs ? $"Weckt: {string.Join(", ", macs)}" : "Weckt die Geräte des Jobs",
            JobKinds.Notice => "Schickt eine Nachricht an die Benutzer",
            JobKinds.Maintenance => $"Setzt den Wartungsmodus für {JobPlan.Span(o.Minutes ?? 0)}",
            JobKinds.Scan => "Sucht nach Schwachstellen",
            _ => "",
        };
    }
}
