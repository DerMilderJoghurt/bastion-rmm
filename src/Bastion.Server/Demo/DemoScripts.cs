using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Data;
using Bastion.Server.Library;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Demo;

/// <summary>Bibliothek der Demo (ab 0.111.0): Kategorien, Skripte, Quellen, SNMP-Vorlagen und ein paar Läufe. Zu GitHub geht in der Demo nichts, die Dateien stehen hier.</summary>
internal static class DemoScripts
{
    public const string Speicher = "Freien Speicher prüfen";
    private const string Repo = "beispiel-it/skripte", Spooler = "Druckwarteschlange aufräumen", Profile = "Alte Benutzerprofile löschen", Temp = "Temporäre Dateien aufräumen";

    private const string SpaceOld = """
        param(
            [int]$Grenze = 10,
            [string]$Ausnahme = ""
        )

        $laufwerke = Get-PSDrive -PSProvider FileSystem
        $knapp = @()
        foreach ($l in $laufwerke) {
            if ($l.Name -eq $Ausnahme) { continue }
            $frei = [math]::Round($l.Free / 1GB, 1)
            if ($frei -lt $Grenze) { $knapp += $l.Name }
        }

        $stand = if ($knapp) { 'error' } else { 'ok' }
        @{ status = $stand; output = @{ knapp = $knapp -join ', ' } } | ConvertTo-Json -Depth 6 -Compress
        """;
    private const string Space = """
        param(
            [int]$Grenze = 10,
            [string]$Ausnahme = ""
        )

        $laufwerke = Get-Volume | Where-Object DriveType -eq 'Fixed' | Where-Object DriveLetter -ne $Ausnahme
        $werte = foreach ($l in $laufwerke) {
            $frei = [math]::Round($l.SizeRemaining / 1GB, 1)
            @{ name = "$($l.DriveLetter):"; frei = $frei; belegt = [math]::Round(100 - $l.SizeRemaining / $l.Size * 100) }
        }
        $knapp = @($werte | Where-Object { $_.frei -lt $Grenze })

        $stand = if ($knapp) { 'error' } else { 'ok' }
        $satz = if ($knapp) { "$($knapp.Count) Laufwerke unter $Grenze GB" } else { 'Überall genug Platz' }
        $kleinster = ($werte.frei | Measure-Object -Minimum).Minimum
        @{ status = $stand; summary = $satz; output = @{ frei_gb = $kleinster; laufwerke = @($werte) } } | ConvertTo-Json -Depth 6 -Compress
        """;
    private const string Queue = """
        param([int]$Minuten = 30)

        $grenze = (Get-Date).AddMinutes(-$Minuten)
        $alt = Get-Printer | Get-PrintJob | Where-Object SubmittedTime -lt $grenze
        if ($alt) {
            Stop-Service Spooler -Force
            Remove-Item "$env:SystemRoot\System32\spool\PRINTERS\*" -Force
            Start-Service Spooler
        }
        "$(@($alt).Count) hängende Aufträge entfernt"
        """;
    private const string Profiles = """
        param(
            [Parameter(Mandatory)][int]$Tage,
            [bool]$NurZeigen = $true
        )

        $grenze = (Get-Date).AddDays(-$Tage)
        $alt = Get-CimInstance Win32_UserProfile | Where-Object { -not $_.Special -and -not $_.Loaded -and $_.LastUseTime -lt $grenze }
        foreach ($p in $alt) {
            $p.LocalPath
            if (-not $NurZeigen) { Remove-CimInstance $p }
        }
        """;
    private const string Clean = """
        $vorher = (Get-Volume -DriveLetter C).SizeRemaining
        Remove-Item "$env:SystemRoot\Temp\*" -Recurse -Force -ErrorAction SilentlyContinue
        Clear-RecycleBin -Force -ErrorAction SilentlyContinue
        $gewonnen = [math]::Round(((Get-Volume -DriveLetter C).SizeRemaining - $vorher) / 1GB, 2)
        "$gewonnen GB frei geworden"
        """;
    private const string Services = """
        # Prüft wichtige Dienste gegen eine Liste
        param([int]$Grenze = 10)

        $fehler = @()
        $soll = Invoke-RestMethod -Uri "https://beispiel.example/werte.json"
        foreach ($dienst in $soll.dienste) {
            if ((Get-Service $dienst).Status -ne 'Running') { $fehler += "$dienst steht" }
        }
        Remove-Item "$env:TEMP\pruefung" -Recurse -Force
        if ($fehler) { $fehler; exit 1 }
        "Alles in Ordnung"
        """;
    private const string Apt = """
        #!/usr/bin/env bash
        # Frischt die Paketlisten auf und zeigt, was sich aktualisieren lässt
        set -euo pipefail

        apt-get update -qq
        anzahl=$(apt list --upgradable 2>/dev/null | grep -c / || true)
        echo "{\"status\":\"ok\",\"summary\":\"$anzahl Pakete lassen sich aktualisieren\",\"output\":{\"pakete\":$anzahl}}"
        """;
    private const string Clock = """
        net stop w32time
        w32tm /unregister
        w32tm /register
        net start w32time
        w32tm /resync /force
        """;
    private const string Journal = """
        #!/usr/bin/env bash
        # Kürzt das Systemprotokoll auf die angegebene Größe
        set -euo pipefail

        grenze="${Grenze_MB:-500}"
        journalctl --rotate
        journalctl --vacuum-size="${grenze}M"
        """;
    private const string Certificates = """
        <#
        .SYNOPSIS
        Warnt vor Ablauf von Zertifikaten.
        #>
        param([int]$Tage = 30)

        $bald = Get-ChildItem Cert:\LocalMachine\My | Where-Object NotAfter -lt (Get-Date).AddDays($Tage)
        if ($bald) { $bald | ForEach-Object { "$($_.Subject): $($_.NotAfter.ToString('dd.MM.yyyy'))" }; exit 2 }
        "Kein Zertifikat läuft bald ab"
        """;
    private const string BitLocker = """
        $offen = Get-BitLockerVolume | Where-Object VolumeStatus -ne 'FullyEncrypted'
        if ($offen) { "Nicht verschlüsselt: $($offen.MountPoint -join ', ')"; exit 1 }
        "Alle Laufwerke sind verschlüsselt"
        """;

    private static readonly ScriptDefinition SpaceNow = new()
    {
        Edition = ScriptSetupDto.Seven, Script = Space, Seconds = 300,
        Inputs = [new("Grenze", "Grenze in GB", ScriptTypes.Number, "10", true, Hint: "Weniger freier Speicher zählt als Fehler."), new("Ausnahme", "Laufwerk auslassen", ScriptTypes.Text, Hint: "Nur der Buchstabe.")],
        Outputs = [new("frei_gb", "Freier Speicher", ScriptTypes.Number)],
        Heal = new(true, Id(Temp)),
        Mask = [new("Grenze", Kind: "slider", Min: 1, Max: 100), new("Ausnahme", Half: true)],
        View =
        [
            new("status"), new("text"), new("big", "frei_gb", "Am wenigsten frei", "GB", Warn: 20, Bad: 10),
            new("table", "laufwerke", "Laufwerke") { Columns = [new("name", "Laufwerk"), new("frei", "Frei", "GB"), new("belegt", "Belegt", "%")] }, new("heat", "laufwerke", "Belegung", "%", Max: 100, Warn: 85, Bad: 95) { Columns = [new("name"), new("belegt")] },
        ],
    };

    /// <summary>Dateien der Quellen, wie sie auf GitHub stünden.</summary>
    private static readonly Dictionary<string, (string Text, SourceMeta? Meta)> Files = new()
    {
        ["scripts/beispieladmin/freien-speicher-pruefen.ps1"] = (Space, Meta(Speicher, "Meldet Laufwerke unter der Grenze und zeigt, wie voll alle sind.", "beispieladmin", "Server und Dienste", "PowerShell 7", true, true, "windows", "2026-12-02", "2026-12-27")),
        ["scripts/muster-it/bitlocker-status-pruefen.ps1"] = (BitLocker, Meta("BitLocker-Status prüfen", "Warnt, wenn ein Laufwerk nicht oder nur teilweise verschlüsselt ist.", "muster-it", "Sicherheit", "PowerShell 5.1", true, false, "windows", "2026-12-12", "2026-12-12")),
        ["scripts/muster-it/abgelaufene-zertifikate-melden.ps1"] = (Certificates, Meta("Abgelaufene Zertifikate melden", "Warnt vor Ablauf, auch bei Zertifikaten im Computerspeicher.", "muster-it", "Sicherheit", "PowerShell 5.1", true, false, "windows", "2026-12-22", "2026-12-22")),
        ["scripts/tuxhelfer/journal-verkleinern.sh"] = (Journal, Meta("Journal verkleinern", "Kürzt das Systemprotokoll auf die angegebene Größe.", "tuxhelfer", "Linux und macOS", "Bash", true, true, "linux", "2026-12-09", "2026-12-15")),
        ["scripts/beispieladmin/temporaere-dateien-aufraeumen.ps1"] = (Clean, Meta(Temp, "Leert Temp-Ordner und den Papierkorb, zeigt den gewonnenen Platz.", "beispieladmin", "Windows", "PowerShell 7", false, true, "windows", "2026-12-18", "2026-12-18")),
        ["rmm/dienste-pruefen.ps1"] = (Services, null), ["rmm/zeitabgleich.cmd"] = (Clock, null), ["rmm/paketquellen.sh"] = (Apt, null),
    };
    private static SourceMeta Meta(string name, string text, string author, string category, string language, bool checks, bool jobs, string os, string created, string changed) => new(Key(name), name, text, author, category, language, checks, jobs, [os], created, changed);
    private static Guid Key(string name) => DemoData.Id("script-key:" + name);

    /// <summary>Ersetzt in der Demo den Abruf bei GitHub.</summary>
    public static byte[]? File(string path) => Files.TryGetValue(path, out var f) ? System.Text.Encoding.UTF8.GetBytes(f.Text.ReplaceLineEndings("\n")) : null;

    /// <summary>Was ein Skript der Bibliothek ausgibt, null = es ist keins von hier.</summary>
    public static (string Output, int Code)? Play(DemoMachine m, IReadOnlyList<DriveDto> drives, string script)
    {
        string text = script.ReplaceLineEndings("\n").TrimEnd();
        bool Is(string known) => known.ReplaceLineEndings("\n").TrimEnd() == text;
        if (Is(Space) || Is(SpaceOld)) return (Room(drives), 0);
        if (Is(Queue)) return ("4 hängende Aufträge entfernt", 0);
        if (Is(Profiles)) return (@"C:\Users\azubi2023" + "\n" + @"C:\Users\praktikum", 0);
        if (Is(Clean)) return ($"{1.2 + m.Index % 7 * .4:0.0} GB frei geworden".Replace('.', ','), 0);
        if (Is(Apt)) return ($"{{\"status\":\"ok\",\"summary\":\"{m.Behind * 3 + 2} Pakete lassen sich aktualisieren\",\"output\":{{\"pakete\":{m.Behind * 3 + 2}}}}}", 0);
        if (Is(BitLocker)) return m.Index % 5 == 0 ? ("Nicht verschlüsselt: D:", 1) : ("Alle Laufwerke sind verschlüsselt", 0);
        if (Is(Certificates)) return ("Kein Zertifikat läuft bald ab", 0);
        return null;
    }

    private static string Room(IReadOnlyList<DriveDto> drives)
    {
        var list = drives.Where(d => d.TotalBytes > 0).Select(d => (Name: d.Name.TrimEnd('\\'), Free: Math.Round(d.FreeBytes / 1073741824d, 1), Used: Math.Round(100 - d.FreeBytes * 100d / d.TotalBytes))).ToList();
        var low = list.Count(d => d.Free < 10);
        return new JsonObject
        {
            ["status"] = low > 0 ? "error" : "ok", ["summary"] = low > 0 ? $"{low} Laufwerke unter 10 GB" : "Überall genug Platz",
            ["output"] = new JsonObject { ["frei_gb"] = list.Count == 0 ? 0 : list.Min(d => d.Free), ["laufwerke"] = new JsonArray([.. list.Select(d => (JsonNode)new JsonObject { ["name"] = d.Name, ["frei"] = d.Free, ["belegt"] = d.Used })]) },
        }.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    public static Guid Id(string name) => DemoData.Id("script:" + name);

    public static async Task CreateAsync(IServiceProvider services, BastionDbContext db, DemoData.World w)
    {
        Dictionary<string, Guid> categories = [];
        foreach (var name in new[] { "Active Directory", "Backup", "Drucker", "Linux und macOS", "Netzwerk", "Server und Dienste", "Sicherheit", "Windows" })
        {
            categories[name] = Guid.CreateVersion7();
            db.ScriptCategories.Add(new() { Id = categories[name], Name = name });
        }
        var repo = new ScriptSourceEntity { Id = Guid.CreateVersion7(), Kind = ScriptSourceEntity.Repo, Name = Repo, Repository = Repo, Branch = "main", Path = "rmm", CreatedUtc = w.Now.AddDays(-30), CreatedBy = w.Admin.Username };
        db.ScriptSources.Add(repo);
        foreach (var (source, folder, commit) in new[] { (repo, "rmm/", "4f1c9ab27e") })
        {
            source.FilesJson = SourceFile.Write([.. Files.Where(f => f.Key.StartsWith(folder, StringComparison.Ordinal)).Select(f => new SourceFile(f.Key, "", f.Value.Text.Length, f.Value.Meta))]);
            (source.Commit, source.CommitUtc, source.CheckedUtc, source.License) = (commit, w.Now.AddDays(-1), w.Now.AddHours(-5), "MIT");
        }
        List<(ScriptEntity Script, Guid Current, Guid? Release)> made = [];
        ScriptEntity Add(string name, string text, string? category, bool checks, bool jobs, ScriptDefinition d, int age, ScriptSourceEntity? source = null, string path = "", ScriptDefinition? newer = null, bool released = true)
        {
            var at = w.Now.AddDays(-age);
            var meta = Files.GetValueOrDefault(path).Meta;
            var s = new ScriptEntity
            {
                Id = Id(name), Key = Key(name), Name = name, Description = text, CategoryId = category is null ? null : categories[category], ForChecks = checks, ForJobs = jobs, ForWorkflows = jobs, CreatedUtc = at, CreatedBy = "k.probe", UpdatedUtc = newer is null ? at : w.Now.AddHours(-5), UpdatedBy = newer is null ? "k.probe" : "Bastion",
                SourceId = source?.Id, Origin = source?.Kind ?? (path.Length > 0 ? "community" : "own"), OriginName = source?.Name ?? (path.Length > 0 ? "Community" : ""), Path = source is null ? "" : path, License = path.Length == 0 ? "" : "MIT", Author = meta?.Author ?? "",
            };
            ScriptVersionEntity Version(int number, ScriptDefinition x, DateTimeOffset when, string commit, string by) => new() { Id = Guid.CreateVersion7(), ScriptId = s.Id, Number = number, DefinitionJson = (x with { Script = x.Script.ReplaceLineEndings("\n") }).ToJson(), Commit = commit, CommitUtc = commit.Length > 0 ? when : null, CreatedUtc = when, CreatedBy = by };
            var first = Version(1, d, at, path.Length == 0 ? "" : "a81d02e94b", "k.probe");
            if (released) (first.ReleasedUtc, first.ReleasedBy) = (at.AddMinutes(20), w.Admin.Username);
            var last = newer is null ? first : Version(2, newer, w.Now.AddDays(-1), "c07be51d3f", "Bastion");
            db.Scripts.Add(s);
            db.ScriptVersions.Add(first);
            if (newer is not null) db.ScriptVersions.Add(last);
            made.Add((s, last.Id, released ? first.Id : null));
            return s;
        }
        ScriptDefinition Five(string script) => new() { Script = script };
        ScriptDefinition Seven(string script) => new() { Script = script, Edition = ScriptSetupDto.Seven };
        var space = Add(Speicher, "Meldet Laufwerke unter der Grenze und zeigt, wie voll alle sind.", "Server und Dienste", true, true, SpaceNow, 26, null, "scripts/beispieladmin/freien-speicher-pruefen.ps1",
            SpaceNow with { Script = Space.Replace("$kleinster = ($werte.frei | Measure-Object -Minimum).Minimum", "# USB-Laufwerke zählen nicht mit\n$kleinster = ($werte.frei | Measure-Object -Minimum).Minimum", StringComparison.Ordinal) });
        Add("BitLocker-Status prüfen", "Warnt, wenn ein Laufwerk nicht oder nur teilweise verschlüsselt ist.", "Sicherheit", true, false, Five(BitLocker), 14, null, "scripts/muster-it/bitlocker-status-pruefen.ps1");
        var queue = Add(Spooler, "Prüft auf hängende Aufträge und leert die Warteschlange.", "Drucker", false, true, Seven(Queue) with { Inputs = [new("Minuten", "Aufträge älter als (Minuten)", ScriptTypes.Number, "30")] }, 40);
        Add(Profile, "Löscht Profile, die seit der angegebenen Zahl an Tagen niemand benutzt hat.", "Windows", false, true, Five(Profiles) with { Inputs = [new("Tage", "Nicht benutzt seit (Tagen)", ScriptTypes.Number, "180", true), new("NurZeigen", "Nur anzeigen, nichts löschen", ScriptTypes.Bool, "true")] }, 60);
        Add(Temp, "Leert Temp-Ordner und den Papierkorb, zeigt den gewonnenen Platz.", "Windows", false, true, Seven(Clean), 35);
        Add("Dienste gegen Liste prüfen", "Prüft wichtige Dienste gegen eine Liste.", null, false, false, Five(Services) with { Inputs = [new("Grenze", "Grenze", ScriptTypes.Number, "10")] }, 1, repo, "rmm/dienste-pruefen.ps1", released: false);
        var apt = Add("Paketquellen aktualisieren", "Frischt die Paketlisten auf und zeigt, was sich aktualisieren lässt.", "Linux und macOS", true, true, new() { Shell = ScriptShells.Bash, Platforms = ["linux"], Script = Apt, Outputs = [new("pakete", "Pakete", ScriptTypes.Number)] }, 22);
        Add("Zeitabgleich reparieren", "Setzt den Zeitdienst zurück und gleicht die Uhr neu ab.", "Netzwerk", false, true, new() { Shell = ScriptShells.Cmd, Script = Clock }, 18, repo, "rmm/zeitabgleich.cmd");
        await db.SaveChangesAsync();
        // Skript und Fassung zeigen aufeinander, deshalb in zwei Schritten.
        foreach (var (s, current, release) in made) (s.CurrentId, s.ReleasedId) = (current, release);

        void Run(ScriptEntity s, string machine, double days, string output, int code = 0, string values = "{}", string by = "k.probe", string state = "ok")
        {
            var at = w.Now.AddDays(-days);
            var (_, root) = ScriptResults.Split(output);
            db.ScriptRuns.Add(new()
            {
                Id = Guid.CreateVersion7(at), ScriptId = s.Id, Number = 1, AgentId = w.Machine(machine).Id, Name = s.Name, Occasion = ScriptRunEntity.ByHand, Actor = by, ValuesJson = values, Seconds = 300, StartedUtc = at, FinishedUtc = at.AddSeconds(3.2), State = state, ExitCode = code, Output = output,
                Message = root is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty("summary", out var t) ? t.GetString() ?? "" : output.Split('\n')[0], Program = machine.Contains("DB", StringComparison.Ordinal) ? "/bin/bash" : @"C:\Program Files\PowerShell\7\pwsh.exe", Milliseconds = 3200,
            });
        }
        Run(queue, "HL-PC-EMPFANG", 3.2, "4 hängende Aufträge entfernt", values: """{"Minuten":"30"}""");
        Run(space, "HAN-SRV-01", 1.4, """{"status":"ok","summary":"Überall genug Platz","output":{"frei_gb":214.6,"laufwerke":[{"name":"C:","frei":214.6,"belegt":72},{"name":"D:","frei":1120,"belegt":61}]}}""", values: """{"Grenze":"10"}""");
        Run(apt, "DO-DB-01", 6, """{"status":"ok","summary":"5 Pakete lassen sich aktualisieren","output":{"pakete":5}}""");

        // Ein Start auf mehreren Geräten und ein selbst eingegebenes Skript (ab 0.117.0).
        void Batch(ScriptEntity? s, string name, ScriptDefinition? own, double days, params (string Machine, string? Output, string? Problem)[] hits)
        {
            var at = w.Now.AddDays(-days);
            var batch = new ScriptBatchEntity { Id = Guid.CreateVersion7(at), Name = name, ScriptId = s?.Id, Number = s is null ? 0 : 1, DefinitionJson = own?.ToJson(), Actor = "k.probe", CreatedUtc = at };
            foreach (var (machine, output, problem) in hits)
            {
                ScriptRunEntity? run = output is null ? null : new()
                {
                    Id = Guid.NewGuid(), BatchId = batch.Id, ScriptId = s?.Id, Number = batch.Number, AgentId = w.Machine(machine).Id, Name = name, Actor = "k.probe", Seconds = 300, StartedUtc = at, FinishedUtc = at.AddSeconds(2.4), State = "ok", ExitCode = 0,
                    Output = output, Message = output.Split('\n')[0], Program = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", Milliseconds = 2400,
                };
                if (run is not null) db.ScriptRuns.Add(run);
                batch.Devices.Add(new() { AgentId = w.Machine(machine).Id, RunId = run?.Id, Problem = problem });
            }
            db.ScriptBatches.Add(batch);
        }
        Batch(queue, queue.Name, null, 2.1, ("HL-PC-EMPFANG", "2 hängende Aufträge entfernt", null), ("HAN-SRV-01", "Keine hängenden Aufträge", null), ("DO-DB-01", null, $"„{queue.Name}“ ist nicht für das Betriebssystem dieses Geräts gedacht."));
        Batch(null, "Zeitzone nachsehen", new() { Script = "(Get-TimeZone).Id" }, 0.8, ("HAN-SRV-01", "W. Europe Standard Time", null));

        // Erfundene Vorlagen mit den Nummern der allgemeinen USV-MIB und einer Nummer, die es nicht gibt. Mitgeliefert wird davon nichts.
        void Template(string name, string category, string maker, string kind, string text, params SnmpTemplateItem[] items)
            => db.SnmpTemplates.Add(new() { Id = DemoData.Id("snmp:" + name), Name = name, Category = category, Maker = maker, DeviceClass = kind, Description = text, ItemsJson = SnmpTemplateItem.Write([.. items.Select(i => i with { Id = DemoData.Id($"snmp:{name}:{i.Name}:{i.Group}") })]), UpdatedUtc = w.Now.AddDays(-9), UpdatedBy = "k.probe" });
        const string Ups = "1.3.6.1.2.1.33.1", Air = "1.3.6.1.4.1.99999.2";
        Template("USV, Akku und Last", "Stromversorgung", "Beispiel", "USV", "Geht mit jeder USV, die sich an die allgemeine USV-MIB hält.",
            new() { Name = "Akkuzustand", Oid = Ups + ".2.1.0", Returns = "Integer", Ok = "2", Map = [new("1", "Unbekannt", "warning"), new("2", "In Ordnung", "ok"), new("3", "Schwach", "critical"), new("4", "Leer", "critical")] },
            new() { Name = "Akkuladung", Oid = Ups + ".2.4.0", Unit = "%", Test = SnmpTemplateItem.Low, Ok = "80", Warn = "40" },
            new() { Name = "Restlaufzeit", Oid = Ups + ".2.3.0", Unit = "min", Test = SnmpTemplateItem.Low, Ok = "20", Warn = "10" },
            new() { Name = "Last je Ausgang", Start = Ups + ".4.4.1.5", Unit = "%", Test = SnmpTemplateItem.High, Ok = "70", Warn = "90" });
        Template("Raumfühler", "Umgebung", "Beispiel", "Klima", "Temperatur und Luftfeuchte im Serverraum, neue und alte Firmware.",
            new() { Name = "Neue Firmware", Group = "Temperatur", Kind = SnmpTemplateItem.Calculated, Formula = "{0}/10", Columns = [Air + ".5.1.3"], Label = Air + ".5.1.2", Unit = "°C", Test = SnmpTemplateItem.High, Ok = "27", Warn = "32", NoValue = ["<-50"] },
            new() { Name = "Alte Firmware", Group = "Temperatur", Oid = Air + ".1.1.0", Unit = "°C", Test = SnmpTemplateItem.High, Ok = "27", Warn = "32" },
            new() { Name = "Luftfeuchte", Start = Air + ".5.1.4", Label = Air + ".5.1.2", Unit = "%", Test = SnmpTemplateItem.High, Ok = "60", Warn = "75", NoValue = ["-1"] });
        await db.SaveChangesAsync();
        await services.GetRequiredService<ScriptIndex>().LoadAsync(db);
        await services.GetRequiredService<SnmpTemplates>().LoadAsync(db);
    }

    /// <summary>Ein Check mit einem Skript samt Verlauf: Vor knapp einem Tag war der Platz knapp, die Selbstheilung hat geholfen.</summary>
    public static async Task UseAsync(IServiceProvider services, BastionDbContext db, DemoData.World w)
    {
        const int Every = 1800;
        var machine = w.Machine("HAN-SRV-01");
        var check = new CheckEntity
        {
            Id = DemoData.Id("check:skript"), AgentId = machine.Id, Sensor = ScriptChecks.SensorId, Name = "Freier Speicher auf allen Laufwerken", IntervalSeconds = Every, CreatedUtc = w.Now.AddDays(-20), CreatedBy = "k.probe", UpdatedUtc = w.Now.AddDays(-20), UpdatedBy = "k.probe",
            Settings = new() { [ScriptChecks.ScriptField] = Id(Speicher).ToString(), [ScriptChecks.ValuesField] = """{"Grenze":{"mode":"fixed","value":"15"}}""" },
        };
        db.Checks.Add(check);
        // Den Check mit der SNMP-Vorlage misst die Demo selbst, aus den Werten der erfundenen USV.
        var ups = await db.NetworkDevices.FirstAsync(d => d.Name == "USV Serverraum");
        db.Checks.Add(new()
        {
            Id = DemoData.Id("check:snmp"), NetworkDeviceId = ups.Id, Sensor = SnmpTemplateSensor.SensorId, Name = "Akku und Last", IntervalSeconds = 300, CreatedUtc = w.Now.AddDays(-3), CreatedBy = w.Admin.Username, UpdatedUtc = w.Now.AddDays(-3), UpdatedBy = w.Admin.Username,
            Settings = new() { ["template"] = DemoData.Id("snmp:USV, Akku und Last").ToString() },
        });
        var state = new CheckStateEntity { CheckId = check.Id, DeviceId = machine.Id, Status = CheckStateEntity.Pending };
        for (var i = 148; i >= 0; i--)
        {
            var at = w.Now.AddSeconds(-(double)i * Every).AddMinutes(-7);
            at = new(at.Ticks - at.Ticks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);
            var (low, free) = (i == 41, i > 41 ? 21.4 - (148 - i) * .06 : 38.2 - (41 - i) * .05);
            if (low) free = 14.8;
            var text = JsonSerializer.Serialize(new { status = low ? "error" : "ok", summary = low ? "1 Laufwerk unter 15 GB" : "Überall genug Platz", output = new { frei_gb = Math.Round(free, 1), laufwerke = new[] { new { name = "C:", frei = Math.Round(free, 1), belegt = Math.Round(100 - free / 2.4) }, new { name = "D:", frei = 1120d, belegt = 61d } } } },
                new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            var took = 1900 + i * 37 % 900;
            var message = low ? "1 Laufwerk unter 15 GB" : "Überall genug Platz";
            db.ScriptRuns.Add(new()
            {
                Id = Guid.CreateVersion7(at), ScriptId = Id(Speicher), Number = 1, AgentId = machine.Id, Name = Speicher, Occasion = ScriptRunEntity.ByCheck, Actor = "Check", CheckId = check.Id, ResultUtc = at, ValuesJson = """{"Grenze":"15"}""", Seconds = 300, StartedUtc = at.AddMilliseconds(-took),
                FinishedUtc = at, State = low ? "bad" : "ok", Message = message, ExitCode = low ? 1 : 0, Output = text, Milliseconds = took, Program = @"C:\Program Files\PowerShell\7\pwsh.exe",
            });
            var row = new CheckResultEntity { CheckId = check.Id, DeviceId = machine.Id, AtUtc = at, Status = (short)(low ? Bastion.Sensors.SensorStatus.Error : Bastion.Sensors.SensorStatus.Ok), Message = message, ValuesJson = CheckEntity.Write(new Dictionary<string, double> { ["frei_gb"] = Math.Round(free, 1), ["runtime"] = Math.Round(took / 1000d, 1) }), DurationMs = took };
            db.CheckResults.Add(row);
            Bastion.Server.Checks.CheckService.Apply(state, row, 1);
            if (low) db.ScriptRuns.Add(new()
            {
                Id = Guid.CreateVersion7(at.AddSeconds(1)), ScriptId = Id(Temp), Number = 1, AgentId = machine.Id, Name = Temp, Occasion = ScriptRunEntity.ByHeal, Actor = "Selbstheilung", CheckId = check.Id, Seconds = 300, StartedUtc = at.AddSeconds(1), FinishedUtc = at.AddSeconds(41), State = "ok",
                Message = "23,9 GB frei geworden", ExitCode = 0, Output = "23,9 GB frei geworden", Milliseconds = 40_200, Program = @"C:\Program Files\PowerShell\7\pwsh.exe",
            });
        }
        db.CheckStates.Add(state);
        await db.SaveChangesAsync();
        await services.GetRequiredService<Bastion.Server.Checks.CheckService>().LoadAsync(db);
    }
}
