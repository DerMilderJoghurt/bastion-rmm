using System.Text.Json.Nodes;
using Bastion.Agent.Actions;
using Bastion.Agent.Guard;
using Bastion.Agent.Interface;
using Bastion.Agent.Platform;
using Bastion.Server.Data;
using Bastion.Server.Defender;
using Bastion.Server.Jobs;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Letzte Funde vom echten Windows zur 0.106.0: Prüfung beim Neustart, BitLocker, Aufgabe des Wächters, Jobs beim Systemstart.</summary>
[Collection(nameof(WindowsFindings3Tests))]
public sealed class WindowsFindings3Tests
{
    private static readonly Task<PowerShellRunner.Result> Hangs = new TaskCompletionSource<PowerShellRunner.Result>().Task;

    private static async Task<(bool Ok, string Message, int Tries, List<string> Late)> OfflineAsync(Func<int, Task<PowerShellRunner.Result>> answer, Func<int, bool>? down = null, int minutes = 60)
    {
        (OfflineScan.Again, OfflineScan.Patience, OfflineScan.Limit) = (TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(1.5), TimeSpan.FromMilliseconds(300));
        var (tries, late) = (0, new List<string>());
        var (ok, message) = await OfflineScan.RunAsync(() => answer(++tries), () => down?.Invoke(tries) == true, _ => { }, late.Add, () => TimeSpan.FromMinutes(minutes));
        return (ok, message, tries, late);
    }

    private static Task<PowerShellRunner.Result> Fails(string error) => Task.FromResult(new PowerShellRunner.Result(1, "", error));
    private static Task<PowerShellRunner.Result> Works => Task.FromResult(new PowerShellRunner.Result(0, "", ""));

    [Fact]
    public async Task Pruefung_beim_Neustart_meldet_erst_Erfolg_wenn_Windows_sie_annimmt()
    {
        Assert.Equal((true, OfflineScan.Restarts, 1), await OfflineAsync(_ => Works) is var a ? (a.Ok, a.Message, a.Tries) : default);
        // Fährt Windows schon herunter, kommt keine Antwort mehr.
        Assert.Equal((true, OfflineScan.Restarts, 1), await OfflineAsync(_ => Hangs, _ => true) is var b ? (b.Ok, b.Message, b.Tries) : default);
        var slow = await OfflineAsync(_ => Hangs);
        Assert.True(slow.Ok);
        Assert.Contains("bereitet die Prüfung noch vor", slow.Message);
    }

    [Fact]
    public async Task Kurz_nach_dem_Hochfahren_versucht_es_der_Agent_noch_einmal()
    {
        var later = await OfflineAsync(n => n < 3 ? Fails("Start-MpWDOScan : Fehler beim Vorgang: 0x8000000A") : Works);
        Assert.Equal((true, 3), (later.Ok, later.Tries));
        var never = await OfflineAsync(_ => Fails("0x8000000a"));
        Assert.False(never.Ok);
        Assert.True(never.Tries > 3);
        Assert.Contains("startet nicht neu", never.Message);
        Assert.Contains("zehn Minuten", never.Message);
    }

    [Fact]
    public async Task Andere_Fehler_kommen_sofort_zurueck()
    {
        var r = await OfflineAsync(_ => Fails("Start-MpWDOScan : Fehler 0x800106ba"));
        Assert.Equal((false, 1), (r.Ok, r.Tries));
        Assert.EndsWith("Defender meldet 0x800106ba.", r.Message);
        Assert.False((await OfflineAsync(_ => throw new InvalidOperationException("kaputt"))).Ok);
    }

    /// <summary>In den ersten Minuten nach dem Hochfahren sind auch andere Fehler oft nur vorläufig.</summary>
    [Fact]
    public async Task Kurz_nach_dem_Hochfahren_wiederholt_der_Agent_auch_andere_Fehler()
    {
        var early = await OfflineAsync(n => n < 3 ? Fails("Start-MpWDOScan : Fehler (0x800106ba)") : Works, minutes: 1);
        Assert.Equal((true, 3), (early.Ok, early.Tries));
        Assert.Equal(1, (await OfflineAsync(_ => Fails("Start-MpWDOScan : Fehler (0x800106ba)"), minutes: 6)).Tries);
        // Fehlt der Teil von Defender ganz, hilft Warten nicht.
        var missing = await OfflineAsync(_ => Fails("Start-MpWDOScan : Fehler (0x80070002)"), minutes: 1);
        Assert.Equal((false, 1), (missing.Ok, missing.Tries));
        Assert.Contains("(0x80070002)", missing.Message);
    }

    [Theory]
    [InlineData("Start-MpWDOScan : Fehler", "Start-MpWDOScan : Fehler (0x80070002)")]
    [InlineData("Fehler 0x800106ba", "Fehler 0x800106ba")]
    [InlineData("", "(0x80070002)")]
    public void Den_Code_nennt_sonst_das_Protokoll(string error, string expected)
    {
        Assert.Equal(expected, OfflineScan.WithCode(error, ["Microsoft Defender Antivirus", null, "Fehlercode: 0x80070002"]));
        Assert.Equal(error, OfflineScan.WithCode(error, [null, "ohne Code"]));
    }

    private const string Reagent = "Konfigurationsinformationen zu Windows RE und Systemwiederherstellung:\r\n\r\n    Status von Windows RE:       {0}\r\n    Ort von Windows RE:          {1}\r\n    BCD-ID:                      00000000-0000-0000-0000-000000000000\r\n    Ort des Wiederherstellungsimages: \r\n    Index:                       0\r\n";

    [Fact]
    public void Wiederherstellungsumgebung_ist_in_jeder_Sprache_zu_erkennen()
    {
        Assert.True(OfflineScan.HasRecovery(0, string.Format(Reagent, "Enabled", @"\\?\GLOBALROOT\device\harddisk0\partition4\Recovery\WindowsRE")));
        Assert.False(OfflineScan.HasRecovery(0, string.Format(Reagent, "Disabled", "")));
        // Nicht lesbar: Dann entscheidet Defender.
        Assert.Null(OfflineScan.HasRecovery(2, string.Format(Reagent, "Disabled", "")));
        Assert.Null(OfflineScan.HasRecovery(0, ""));
        Assert.Null(OfflineScan.HasRecovery(null, ""));
    }

    [Theory]
    [InlineData("windows", "Microsoft Windows Server 2025 Standard", "X64", "Windows Server")]
    [InlineData("windows", "Microsoft Windows 11 Pro", "Arm64", "ARM")]
    [InlineData("windows", "Microsoft Windows 11 Pro", "X64", null)]
    [InlineData("linux", "Ubuntu Server", "Arm64", null)]
    public void Auf_Servern_und_mit_ARM_gibt_es_die_Pruefung_beim_Neustart_nicht(string platform, string os, string architecture, string? said)
    {
        var never = OfflineRisk.Never(new AgentEntity { OsPlatform = platform, OsDescription = os, Architecture = architecture });
        if (said is null) Assert.Null(never); else Assert.Contains(said, never);
    }

    [Fact]
    public async Task Ein_spaeter_Fehler_wird_nachgetragen()
    {
        var gate = new TaskCompletionSource<PowerShellRunner.Result>();
        var r = await OfflineAsync(_ => gate.Task);
        Assert.True(r.Ok);
        Assert.Empty(r.Late);
        gate.SetResult(new(1, "", "0x800106ba"));
        for (var i = 0; i < 100 && r.Late.Count == 0; i++) await Task.Delay(20);
        Assert.Contains("0x800106ba", Assert.Single(r.Late));
    }

    private const string Log = "\uFEFFHEAD APPEND=1\r\nSTART\t2026/12/20 08:00:00:100 TID:1 PID:2\r\nINFO\t2026/12/20 08:03:00:000 TID:1 PID:2\r\nScan completed successfully, attempting to clean any active malware.  Number of threats from scan: 3\r\nINFO\t2026/12/20 08:03:00:000 TID:1 PID:2\r\nOffline scan completed with 0x00000000\r\nFINISH\t2026/12/20 08:03:01:000 TID:1 PID:2\r\n"
        + "START\t2026/12/28 11:52:00:617 TID:816 PID:932\r\nINFO\t2026/12/28 11:52:06:798 TID:816 PID:932\r\nAutomatic scan started\r\nINFO\t2026/12/28 11:54:20:793 TID:816 PID:932\r\nScan completed successfully, attempting to clean any active malware.  Number of threats from scan: 0\r\nINFO\t2026/12/28 11:54:20:804 TID:816 PID:932\r\nOffline scan completed with 0x00000000\r\nFINISH\t2026/12/28 11:54:20:808 TID:1796 PID:932\r\n";

    [Fact]
    public void Ergebnis_der_Pruefung_aus_dem_Log()
    {
        // Es zählt nur der letzte Lauf.
        Assert.Equal(new OfflineResult.Run(new(0, 2, 20), 0, "0x00000000"), OfflineResult.Parse(Log));
        Assert.Equal(new OfflineResult.Run(new(0, 3, 1), 3, "0x00000000"), OfflineResult.Parse(Log[..Log.LastIndexOf("START", StringComparison.Ordinal)]));
        // Ein abgebrochener Lauf erbt nichts vom vorigen.
        Assert.Equal(new OfflineResult.Run(TimeSpan.Zero, null, null), OfflineResult.Parse(Log + "START\t2026/12/29 07:00:00:000 TID:1 PID:2\r\n"));
        Assert.Null(OfflineResult.Parse(""));
    }

    [Fact]
    public void Ergebnis_nur_zum_eigenen_Auftrag()
    {
        var asked = new DateTimeOffset(2026, 12, 28, 10, 17, 14, TimeSpan.Zero);
        var (boot, end, order) = (asked.AddMinutes(37.3), asked.AddMinutes(37.1), new OfflineResult.Order(asked, "x"));
        var run = OfflineResult.Parse(Log);
        // Noch nicht neu gestartet.
        Assert.Null(OfflineResult.Judge(order, asked.AddMinutes(5), asked.AddHours(-1), end, run, null));
        var good = OfflineResult.Judge(order, boot.AddMinutes(1), boot, end, run, end)!;
        Assert.Equal((true, "Fertig, nichts gefunden.", AvArea.Offline, end - new TimeSpan(0, 2, 20), end), (good.Ok, good.Result, good.Kind, good.StartedUtc, good.EndedUtc!.Value));
        Assert.Contains("3 Funde", OfflineResult.Judge(order, boot, boot, end, run! with { Threats = 3 }, null)!.Result);
        Assert.False(OfflineResult.Judge(order, boot, boot, end, run with { Code = "0x80070005" }, null)!.Ok);
        // Die Logdatei ist von früher: erst warten, dann sagen, dass nichts lief.
        Assert.Null(OfflineResult.Judge(order, boot.AddMinutes(1), boot, asked.AddDays(-3), run, asked.AddDays(-3)));
        Assert.Contains("nicht gelaufen", OfflineResult.Judge(order, boot.AddMinutes(4), boot, asked.AddDays(-3), run, null)!.Result);
        // Ohne Logdatei hilft die Registrierung.
        Assert.True(OfflineResult.Judge(order, boot.AddMinutes(1), boot, null, null, end)!.Ok);
    }

    [Fact]
    public void Zeit_aus_der_Registrierung()
    {
        var at = new DateTimeOffset(2026, 12, 28, 10, 54, 20, TimeSpan.Zero);
        Assert.Equal(at, OfflineResult.Time(BitConverter.GetBytes(at.ToFileTime())));
        Assert.Null(OfflineResult.Time(new byte[8]));
        Assert.Null(OfflineResult.Time([1, 2]));
    }

    [Theory]
    [InlineData("<Settings><Enabled>false</Enabled></Settings>", true)]
    [InlineData("<Settings><Enabled>true</Enabled></Settings>", false)]
    [InlineData("<Settings></Settings>", false)]
    [InlineData("<Triggers><BootTrigger><Enabled>false</Enabled></BootTrigger></Triggers><Settings/>", false)]
    [InlineData("<kaputt", false)]
    public void Deaktivierte_Aufgabe_des_Waechters(string inner, bool off)
        => Assert.Equal(off, GuardKeeper.IsOff($"\uFEFF<?xml version=\"1.0\" encoding=\"UTF-16\"?>\n<Task xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">{inner}</Task>"));

    [Fact]
    public void Die_eigene_Aufgabe_ist_an() => Assert.False(GuardKeeper.IsOff(GuardKeeper.TaskXml));

    private static BitLockerKeyEntity Volume(string drive, bool? on, bool key = false) => new() { Drive = drive, Protected = on, Secret = key ? "x" : null, Current = true };

    [Fact]
    public void Hinweis_zu_BitLocker()
    {
        string? Kind(string? issue, params BitLockerKeyEntity[] rows) => OfflineRisk.Judge("C:", rows, issue, r => r.Secret == "x")?.Kind;
        Assert.Equal(OfflineRisk.Key, Kind(null, Volume("C:", true, true), Volume("D:", true)));
        Assert.Equal(OfflineRisk.NoKey, Kind(null, Volume("C:", true), Volume("D:", true, true)));
        // Der gespeicherte Schlüssel lässt sich nicht mehr lesen.
        Assert.Equal(OfflineRisk.NoKey, OfflineRisk.Judge("C:", [Volume("C:", true, true)], null, _ => false)?.Kind);
        Assert.Null(Kind(null, Volume("C:", false, true)));
        Assert.Equal(OfflineRisk.Unknown, Kind(null, Volume("C:", null)));
        Assert.Equal(OfflineRisk.Unknown, Kind(null));
        Assert.Equal(OfflineRisk.Unknown, Kind(BitLockerIssueDto.Error));
        Assert.Null(Kind(BitLockerIssueDto.Feature));
        Assert.Null(Kind(BitLockerIssueDto.Unavailable));
    }

    [Theory]
    [InlineData("{}", false)]
    [InlineData("{\"bitLockerChecked\":true}", true)]
    [InlineData("{\"bitLockerChecked\":\"true\"}", true)]
    [InlineData("{\"bitLockerChecked\":false}", false)]
    [InlineData("{\"bitLockerChecked\":{}}", false)]
    [InlineData("{\"suspendBitLocker\":true}", true)]
    public void Bestaetigung_des_Hinweises(string data, bool yes) => Assert.Equal(yes, OfflineRisk.Confirmed((JsonObject)JsonNode.Parse(data)!));

    [Fact]
    public void Anhalten_geht_nur_bei_sicherem_Schutz()
    {
        Assert.True(new OfflineRisk(OfflineRisk.Key, "C:").CanSuspend);
        Assert.False(new OfflineRisk(OfflineRisk.Unknown, "C:").CanSuspend);
        Assert.Contains(OfflineRisk.Suspend, new OfflineRisk(OfflineRisk.NoKey, "C:").Refusal);
        Assert.DoesNotContain(OfflineRisk.Suspend, new OfflineRisk(OfflineRisk.Unknown, "C:").Refusal);
    }

    [Fact]
    public void Jobs_beim_Systemstart_warten_nicht_auf_die_naechste_Runde()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), JobService.SettleOf(JobRunEntity.ByBoot, JobKinds.Cmd));
        Assert.Equal(TimeSpan.FromSeconds(30), JobService.SettleOf(JobRunEntity.ByBoot, JobKinds.Power));
        Assert.Equal(TimeSpan.FromSeconds(30), JobService.SettleOf(JobRunEntity.BySlot, JobKinds.Cmd));
    }

    // ---- Gesperrte und getrennte Sitzungen: Der Agent fragt die Fenster selbst ----

    /// <param name="windows">Je Fenster „Programm Sichtbar Antwort“: 1vY = Programm 1, sichtbar, stimmt zu. N = lehnt ab, S = schweigt, U = nicht erreichbar. h = unsichtbar.</param>
    /// <param name="resumed">Diese Fenster hören, dass es doch weitergeht.</param>
    [Theory]
    [InlineData("1vY 1hY 2hY", null, null, "")]
    // Fenster von Windows selbst lassen sich nicht fragen, das ist keine Ablehnung.
    [InlineData("1hU 2vU 3vY", null, null, "")]
    [InlineData("1vY 2vN 3vY", null, "P2", "0 1")]
    // Offenes Fenster „Speichern?“: Es antwortet nicht und bleibt in Ruhe.
    [InlineData("1vY 2vS 3vY", null, "P2", "0")]
    // Hilfsprozesse ohne sichtbares Fenster halten Windows auch sonst nicht auf, außer sie nennen einen Grund.
    [InlineData("1hN 1hN 2hS 3vY", null, null, "")]
    [InlineData("1hN 3vY", "Sicherung läuft", "P1", "1 0")]
    // Das unsichtbare Fenster lehnt ab, das Programm hat aber auch ein sichtbares.
    [InlineData("1hN 1vY", null, "P1", "0")]
    public void Fenster_duerfen_das_Abmelden_ablehnen(string windows, string? reason, string? program, string resumed)
    {
        var all = windows.Split(' ');
        List<nint> asked = [], back = [];
        var answer = SessionWindows.Poll([.. all.Select((w, i) => new SessionWindows.Window(i, (uint)(w[0] - '0'), w[1] == 'v'))],
            (h, wait) => { asked.Add(h); Assert.InRange(wait.TotalSeconds, 1, 5); return all[(int)h][2] switch { 'Y' => SessionWindows.Reply.Yes, 'N' => SessionWindows.Reply.No, 'S' => SessionWindows.Reply.Silent, _ => SessionWindows.Reply.Unreachable }; },
            h => all[(int)h][2] == 'N' ? reason : null, back.Add, id => "P" + id);
        Assert.Equal(program, answer.Program);
        Assert.Equal(program is null ? null : reason, answer.Reason);
        Assert.Equal(resumed.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(h => (nint)int.Parse(h)), back);
        Assert.Equal(asked.Count, asked.Distinct().Count());
        // So kommt die Antwort aus der Sitzung zum Dienst.
        Assert.Equal(windows.Contains('S') && program is not null ? 2u : null, answer.Opened);
        Assert.Equal(answer, System.Text.Json.JsonSerializer.Deserialize<SignOut.Answer>(System.Text.Json.JsonSerializer.Serialize(answer)));
    }

    /// <summary>Ab der zweiten Frage öffnet niemand ein zweites Fenster „Speichern?“.</summary>
    [Theory]
    [InlineData("", true, false)]
    [InlineData("2", false, false)]
    [InlineData("", false, true)]
    [InlineData("9", false, true)]
    [InlineData(null, true, true)]
    public void Wer_schon_fragt_wird_nicht_noch_einmal_gefragt(string? spared, bool dialog, bool asks)
    {
        var asked = 0;
        var answer = SessionWindows.Poll([new(1, 1, true), new(2, 2, true, dialog)], (_, _) => { asked++; return SessionWindows.Reply.Yes; }, _ => null, _ => { }, id => "P" + id,
            spared?.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(uint.Parse).ToList());
        Assert.Equal(asks ? 2 : 0, asked);
        Assert.Equal((asks ? null : "P2", null), (answer.Program, answer.Opened));
    }

    [Theory]
    [InlineData("  Dokument1 ist\r\n nicht gespeichert.\0 ", "Dokument1 ist nicht gespeichert")]
    [InlineData("\0 \n", null)]
    [InlineData(null, null)]
    public void Der_Grund_eines_Programms_passt_in_einen_Satz(string? text, string? tidy) => Assert.Equal(tidy, SessionWindows.Tidy(text));

    [Theory]
    [InlineData(20_005, "Windows meldet Fehler 5, ")]
    [InlineData(0, null)]
    [InlineData(1, null)]
    [InlineData(null, null)]
    [InlineData(unchecked((int)0xC000026B), null)]
    public void Nur_eine_Ablehnung_von_Windows_gilt_als_gescheitertes_Abmelden(int? code, string? start)
    {
        // Beim Abmelden reißt Windows auch das eigene Programm mit, mit beliebigem Code.
        var problem = SignOut.Problem(code);
        if (start is null) Assert.Null(problem); else Assert.StartsWith(start, problem);
    }

    [Theory]
    [InlineData("""
        gibtsnicht not installed. The package was not found with the source(s) listed.
         Source(s): 'https://nuget.example.com/v3/index.json'
         NOTE: When you specify explicit sources, it overrides default sources.
        Please see https://docs.chocolatey.org/en-us/troubleshooting for more 
         assistance.

        Chocolatey installed 0/1 packages. 1 packages failed.
         See the log for details (C:\\ProgramData\\chocolatey\\logs\\chocolatey.log).

        Failures
         - gibtsnicht - gibtsnicht not installed. The package was not found with the source(s) listed.
         Source(s): 'https://nuget.example.com/v3/index.json'
        Please see https://docs.chocolatey.org/en-us/troubleshooting for more 
         assistance.
        """, "gibtsnicht not installed. The package was not found with the source(s) listed.")]
    [InlineData("Failures\n - beispiel (exited 1603) - Error while running 'C:\\beispiel.ps1'.\n See log for details.\n", "beispiel (exited 1603) - Error while running 'C:\\beispiel.ps1'.")]
    [InlineData("irgendetwas\nletzte Zeile", "letzte Zeile")]
    public void Choco_nennt_den_Grund_und_nicht_das_letzte_Wort(string output, string reason)
        => Assert.Equal("choco meldet 1: " + reason, AppManagers.Failure(new("choco.exe", ["install", "beispiel"], "choco", c => c == 0), 1, InstallJobs.LastLine(output), output));

    [Fact]
    public void Aus_Downloads_bleiben_Pfad_und_Adresse_ohne_Token()
    {
        var t = AntivirusCollector.Threat(new Dictionary<string, object?>
        {
            ["ThreatID"] = 42L, ["ThreatStatusID"] = (byte)3,
            ["Resources"] = new[] { @"webfile:_C:\Temp\a.zip|https://nutzer:geheim@files.example.com/a.zip?sig=geheim&token=geheim|pid:12,ProcessStart:34", @"file:_C:\Temp\a.zip", @"containerfile:_C:\Temp\b.zip", "CmdLine:_curl.exe https://example.com/b?key=geheim -o b" },
        }, null, _ => null);
        Assert.Equal([@"C:\Temp\a.zip", @"C:\Temp\b.zip", "curl.exe https://example.com/b -o b"], t.Files);
        Assert.Equal("https://files.example.com/a.zip", t.Origin);

        Assert.Equal("X: https://example.com/a.zip, Grund: Test", AvThreatDto.Plain("X: https://example.com/a.zip?sig=1,2, Grund: Test"));

        // Ein älterer Agent schickt noch alles, der Server speichert es trotzdem nicht. Ein zweites Mal ändert sich nichts.
        var old = System.Text.Json.JsonSerializer.Serialize(new AntivirusStateDto([], Threats: [t with { Files = [@"C:\a.exe|https://example.com/a.exe?sig=geheim#geheim|pid:1"], Origin = null }]), System.Text.Json.JsonSerializerOptions.Web);
        var saved = Bastion.Server.Agents.SnapshotStore.Normalize(AvArea.Area, old)!;
        Assert.DoesNotContain("geheim", saved);
        Assert.Contains("https://example.com/a.exe", saved);
        Assert.Equal(saved, Bastion.Server.Agents.SnapshotStore.Normalize(AvArea.Area, saved));
    }

    [Theory]
    [InlineData(7, false, "gone")]
    [InlineData(103, false, "gone")]
    [InlineData(1, false, "removed")]
    [InlineData(7, true, "open")]
    [InlineData(103, null, "open")]
    [InlineData(3, false, "quarantine")]
    public void Offen_ist_ein_Fund_nur_solange_Defender_ihn_aktiv_nennt(int status, bool? active, string state)
        => Assert.Equal(state, AntivirusCollector.Threat(new Dictionary<string, object?> { ["ThreatID"] = 42L, ["ThreatStatusID"] = status }, active is { } a ? new Dictionary<string, object?> { ["ThreatName"] = "Beispiel", ["IsActive"] = a } : null, _ => null).State);

    [Fact]
    public void Jeder_Weg_zu_einem_Windows_Konto_verlangt_danach_ein_Kennwort()
    {
        // New-LocalUser lässt „Kennwort nicht erforderlich“ stehen. Wer hier ein Konto anlegt oder ein Kennwort setzt, muss es wegnehmen.
        var root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "src", "Bastion.Agent"))) root = Path.GetDirectoryName(root)!;
        var files = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.*", SearchOption.AllDirectories).Where(f => Path.GetExtension(f) is ".cs" or ".ps1" && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Name: Path.GetFileName(f), Lines: File.ReadAllLines(f))).Where(f => f.Lines.Any(l => l.Contains("New-LocalUser ", StringComparison.Ordinal) || l.Contains("Set-LocalUser -Name $name -Password ", StringComparison.Ordinal))).ToList();
        Assert.Equal(["AdminAccountActions.cs", "LocalUserActions.cs"], files.Select(f => f.Name).Order());
        Assert.All(files, f => Assert.Contains(f.Lines, l => l.Contains("try { Set-NeedsPassword $name }", StringComparison.Ordinal)));
    }

    [Fact]
    public void Der_erste_Scan_wartet_auf_das_erste_Inventar_aber_nicht_ewig()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.True(Bastion.Server.Vulnerabilities.VulnScans.WaitsForInventory(null, now.AddMinutes(-3), now));
        Assert.True(Bastion.Server.Vulnerabilities.VulnScans.WaitsForInventory(null, null, now));
        Assert.False(Bastion.Server.Vulnerabilities.VulnScans.WaitsForInventory(null, now.AddMinutes(-16), now));
        Assert.False(Bastion.Server.Vulnerabilities.VulnScans.WaitsForInventory(now.AddDays(-1), now, now));
    }
}
