using Bastion.Agent.Actions;
using Bastion.Agent.Interface;
using Bastion.Agent.Remote;
using Bastion.Agent.Remote.Background;
using Bastion.Server.Pages;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Bastion.Tests;

/// <summary>Was der Agent ab 0.75.0 am Gerät tut: Programme beenden und wieder starten, Nachrichten zeigen, verborgene Fenster zeichnen.</summary>
public class AppRestartTests
{
    private sealed class App(int stubborn, params RunningApp[] running) : IAppControl
    {
        private List<RunningApp> _running = [.. running];
        public readonly List<string> Log = [];
        public bool StartFails;
        public Task<IReadOnlyList<RunningApp>> RunningAsync() => Task.FromResult<IReadOnlyList<RunningApp>>([.. _running]);
        // stubborn: 0 = schließt sich, 1 = nur mit Gewalt, 2 = gar nicht
        public Task AskToQuitAsync(IReadOnlyList<RunningApp> apps) { Log.Add("fragen"); if (stubborn == 0) _running = []; return Task.CompletedTask; }
        public Task KillAsync(IReadOnlyList<RunningApp> apps) { Log.Add("erzwingen"); if (stubborn == 1) _running = []; return Task.CompletedTask; }
        public Task StartAsync(RunningApp app) { Log.Add($"start {app.Session}"); return StartFails ? throw new InvalidOperationException("weg") : Task.CompletedTask; }
    }

    private static readonly RunningApp Editor = new(10, "1", @"C:\Beispiel\editor.exe"), Helper = new(11, "1", null), Second = new(12, "2", @"C:\Beispiel\editor.exe");

    private static async Task<(string? Error, string Steps)> Run(App app, QuitMode mode, string? result = null)
    {
        var error = await AppRestart.RunAsync("Editor", app, mode, () => { app.Log.Add("update"); return Task.FromResult(result); }, _ => { }, TimeSpan.FromMilliseconds(40));
        return (error, string.Join(",", app.Log));
    }

    [Fact]
    public async Task Programm_wird_beendet_aktualisiert_und_je_Benutzer_einmal_gestartet()
    {
        Assert.Equal((null, "fragen,update,start 1,start 2"), await Run(new(0, Editor, Helper, Second), QuitMode.Ask));
        Assert.Equal((null, "update"), await Run(new(0, Editor), QuitMode.Leave));
        // War es zu, bleibt es zu.
        Assert.Equal((null, "update"), await Run(new(0), QuitMode.Ask));
        // Auch nach einem Fehlschlag soll der Benutzer weiterarbeiten können.
        Assert.Equal(("Fehler 5", "fragen,update,start 1"), await Run(new(0, Editor), QuitMode.Ask, "Fehler 5"));
        Assert.Equal((null, "fragen,update,start 1"), await Run(new(0, Editor) { StartFails = true }, QuitMode.Ask));
    }

    [Fact]
    public async Task Wer_nicht_reagiert_wird_nur_auf_Wunsch_erzwungen()
    {
        var (error, steps) = await Run(new(1, Editor), QuitMode.Ask);
        Assert.Contains("nichts geändert", error);
        Assert.Equal("fragen", steps);
        Assert.Equal((null, "fragen,erzwingen,update,start 1"), await Run(new(1, Editor), QuitMode.Force));
    }

    [Theory]
    [InlineData(@"C:\Program Files\Beispiel\", @"C:\Program Files\Beispiel")]
    [InlineData(@"""C:\Users\erika\AppData\Local\Beispiel""", @"C:\Users\erika\AppData\Local\Beispiel")]
    [InlineData(@"C:\Program Files", null)]
    [InlineData(@"C:\Users\erika", null)]
    [InlineData(@"C:\Users\erika\AppData\Local", null)]
    [InlineData(@"C:\Windows\System32", null)]
    [InlineData(@"C:\", null)]
    [InlineData(@"C:\Beispiel\..\Windows", null)]
    [InlineData(null, null)]
    public void Beendet_wird_nur_im_eigenen_Ordner(string? path, string? folder) => Assert.Equal(folder, AppRestart.OwnFolder(path));

    [Fact]
    public void Dienste_und_fremde_Ordner_bleiben_aussen_vor()
    {
#pragma warning disable CA1416 // reine Auswahl, läuft überall
        var found = WindowsAppControl.Select([new(1, 0, 0, @"C:\Beispiel\dienst.exe"), new(10, 4, 1, @"C:\beispiel\editor.exe"), new(11, 10, 1, @"C:\Beispiel\hilfe.exe"), new(12, 4, 1, @"C:\Beispiel2\x.exe")], @"C:\Beispiel");
#pragma warning restore CA1416
        Assert.Equal([new(10, "1", @"C:\beispiel\editor.exe"), new(11, "1", null)], found);
        var mac = MacAppControl.Select("  77   501 /Applications/Beispiel.app/Contents/MacOS/Beispiel\n 78 501 /Applications/Beispiel.app/Contents/Frameworks/Hilfe\n 79 0 /Applications/Beispiel.app/Contents/MacOS/Dienst\n 80 501 /Applications/Beispiel.app2/x\n", "/Applications/Beispiel.app");
        Assert.Equal([new(77, "501", "/Applications/Beispiel.app"), new(78, "501", null)], mac);
    }

    // ---------- Fortschritt mehrerer Updates ----------

    [Theory]
    [InlineData("  45 %", 0.45)]
    [InlineData("██████ 12.0 MB / 48.0 MB", 0.25)]
    [InlineData("512 KB / 1 MB", 0.512)]
    [InlineData("Version 12.5", null)]
    [InlineData("900 %", null)]
    public void Anteil_steht_in_der_Ausgabe(string line, double? share) => Assert.Equal(share, UpdateRuns.ShareOf(line));

    [Fact]
    public void Balken_geht_nur_vorwaerts()
    {
        var runs = new UpdateRuns();
        runs.Plan([("a", "Editor"), ("b", "Player")]);
        runs.Begin(0, "Editor wird aktualisiert");
        var last = 0;
        foreach (var line in new[] { "Downloading https://example.com/a\n", "10 %\r", "8", "0 %\r", "20 %\r", "Installing\n", "Downloading https://example.com/b\n", "5 %\r" })
        {
            runs.Read(line);
            var (percent, _) = runs.Now();
            Assert.InRange(percent, last, 49);
            last = percent;
        }
        Assert.Equal(35, last);
        runs.End(null);
        runs.Begin(1, "Player wird aktualisiert");
        Assert.Equal((50, "Player wird aktualisiert (2 von 2) …"), runs.Now());
        runs.End("Fehler 5");
        Assert.Equal(["done", "failed"], runs.List().Select(r => r.State));
    }

    [Fact]
    public void Bios_nur_einzeln_und_nichts_Unbekanntes()
    {
        Assert.Null(UpdateManager.ExtraRefusal([VendorUpdates.BiosId]));
        Assert.Contains("BIOS", UpdateManager.ExtraRefusal([VendorUpdates.BiosId, VendorUpdates.DriverId]));
        Assert.NotNull(UpdateManager.ExtraRefusal([]));
        Assert.NotNull(UpdateManager.ExtraRefusal(["quatsch; rm"]));
    }

    [Fact]
    public void Eigene_Updates_bleiben_im_Verlauf()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "kaputt");
            var list = new UpdateSuccesses(file);
            for (var i = 0; i < 205; i++) list.Record(new($"u{i}", $"Update {i}", null, null, null, null, "installed", DateTimeOffset.UtcNow, false));
            var read = new UpdateSuccesses(file).List();
            Assert.Equal((200, "u204"), (read.Count, read[0].Id));
        }
        finally { File.Delete(file); }
    }

    // ---------- Nachricht an Benutzer ----------

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Pc : IDisposable
    {
        public readonly string Folder = Directory.CreateTempSubdirectory("bastion-notice-").FullName;
        public readonly Clock Clock = new();
        public List<NoticeScreen> Screens = [new(1, @"PC-01\erika", "active"), new(2, @"PC-01\max", "locked")];
        public readonly List<NoticeStateDto> Told = [];
        public readonly List<string> Wall = [];
        public NoticeBoard Board;
        public Pc() => Board = Open();
        public NoticeBoard Open() => new(Options.Create(new Bastion.Agent.AgentOptions { DataDirectory = Folder }), null!, new ChatRooms(null!, NullLogger<ChatRooms>.Instance, Clock), NullLogger<NoticeBoard>.Instance, Clock)
        {
            Screens = () => Screens, Names = (_, account) => account, Report = s => { Told.AddRange(s); return Task.CompletedTask; }, Wall = (_, text) => { Wall.Add(text); return Task.CompletedTask; },
        };
        public Task<AgentActionResult> Send(int timeout = 0, params string[] accounts)
            => Board.AddAsync(System.Text.Json.JsonSerializer.Serialize(new NoticeDto(Guid.NewGuid(), "Wartung", "Heute um 18 Uhr.\0", timeout, false, accounts, "Tina Technik", "", "", null, Clock.Now), System.Text.Json.JsonSerializerOptions.Web));
        public void Dispose() => Directory.Delete(Folder, true);
    }

    private static readonly InterfaceCaller Erika = new(1, @"PC-01\erika"), Max = new(2, @"PC-01\max");

    [Fact]
    public async Task Rueckmeldung_je_Benutzer()
    {
        using var pc = new Pc();
        Assert.True((await pc.Send()).Ok);
        // Ein Fenster geht nur dort auf, wo jemand hinsieht.
        Assert.Equal([1u], pc.Board.Check().Select(s => s.Key));
        var view = pc.Board.Current(Erika);
        Assert.Equal(("Heute um 18 Uhr.", 0, false), (view.Text, view.Total, view.Quit));
        Assert.Empty(pc.Board.Check());
        Assert.True(pc.Board.Confirm(Erika, view.Id).Ok);
        Assert.True(pc.Board.Current(Erika).Quit);
        await pc.Board.TellAsync();
        Assert.Equal([(@"PC-01\erika", NoticeStates.Confirmed)], pc.Told.Select(t => (t.Account, t.State)));
        // Ein Neustart des Agents vergisst den anderen nicht.
        pc.Board = pc.Open();
        pc.Screens = [new(2, @"PC-01\max", "active")];
        Assert.Equal([2u], pc.Board.Check().Select(s => s.Key));
        pc.Screens = [];
        pc.Board.Check();
        pc.Clock.Now += TimeSpan.FromMinutes(1);
        pc.Board.Check();
        await pc.Board.TellAsync();
        Assert.Equal(NoticeStates.Missed, pc.Told[^1].State);
        Assert.False(pc.Board.Any);
    }

    [Fact]
    public async Task Zeit_laeuft_erst_ab_dem_Anzeigen()
    {
        using var pc = new Pc();
        await pc.Send(60, "pc-01\\ERIKA", @"PC-01\weg");
        pc.Clock.Now += TimeSpan.FromMinutes(5);
        Assert.Equal(60000, pc.Board.Current(Erika).Left);
        Assert.True(pc.Board.Current(Max).Quit); // war nicht gemeint
        pc.Clock.Now += TimeSpan.FromSeconds(61);
        Assert.True(pc.Board.Current(Erika).Quit);
        await pc.Board.TellAsync();
        Assert.Equal([NoticeStates.Closed], pc.Told.Select(t => t.State));
    }

    [Fact]
    public async Task Ohne_Angemeldete_geht_sie_an_alle_Terminals()
    {
        using var pc = new Pc { Screens = [] };
        Assert.True((await pc.Send()).Ok);
        Assert.Equal(["Heute um 18 Uhr."], pc.Wall);
        Assert.False((await pc.Board.AddAsync("{}")).Ok);
        Assert.False((await pc.Board.AddAsync("kaputt")).Ok);
    }

    // ---------- Hintergrundmodus ----------

    [Fact]
    public void Vorderes_Fenster_wird_zuerst_gezeichnet()
    {
        var pace = new PaintPace();
        Assert.True(pace.Due(0, false, 9999));
        pace.Done(100, 10, true);
        Assert.False(pace.Due(105, true, 0));
        Assert.True(pace.Due(110, true, 0));
        Assert.False(pace.Due(110, false, 0));
        for (var i = 0; i < 20; i++) pace.Done(200, 10, false);
        Assert.Equal(150, pace.Pause(true, 5000)); // vorn, aber nichts ändert sich
        Assert.Equal(10, pace.Pause(true, 100));   // gerade getippt
        Assert.Equal(1000, pace.Pause(false, 100));
        pace.Done(300, 60000, true);
        Assert.Equal(2000, pace.Pause(true, 0));   // auch sehr langsame Fenster kommen wieder dran
        pace.Failed(400);
        Assert.True(pace.Hung);
        Assert.Equal(500, pace.Pause(true, 0));
    }

    [Fact]
    public void Verdeckte_Fenster_brauchen_kein_Bild()
    {
        TileRect window = new(10, 10, 100, 100);
        Assert.True(PaintPace.Covered(window, [new(0, 0, 200, 200)]));
        Assert.False(PaintPace.Covered(window, [new(0, 0, 60, 200), new(60, 0, 200, 200)])); // zwei halbe zählen nicht, das wäre geraten
        Assert.False(PaintPace.Covered(window, []));
    }

    [Theory]
    [InlineData(-1, -1)]
    [InlineData(2, 2)]
    [InlineData(0, 1)]
    [InlineData(50, 50)]
    public void Ausschnitt_landet_an_der_richtigen_Stelle(int x, int y)
    {
        const int size = 3, screenSize = 4;
        var source = new byte[(size + 1) * (size + 1) * 4];
        for (var i = 0; i < source.Length; i++) source[i] = (byte)(i / 4 + 1);
        var screen = new byte[screenSize * screenSize * 4];
        // Das Fensterbild hat links und oben einen unsichtbaren Rand von einem Bildpunkt.
        PaintPace.Copy(source, size + 1, size + 1, 1, 1, screen, screenSize, screenSize, new(x, y, size, size));
        for (var row = 0; row < screenSize; row++)
            for (var column = 0; column < screenSize; column++)
            {
                var inside = column >= x && column < x + size && row >= y && row < y + size;
                Assert.Equal(inside ? (row - y + 1) * (size + 1) + column - x + 1 + 1 : 0, screen[(row * screenSize + column) * 4]);
            }
    }

    // ---------- Anmeldung ----------

    [Theory]
    [InlineData("/devices/1?tab=updates", "/devices/1?tab=updates")]
    [InlineData("/login?returnUrl=/", "/")]
    [InlineData("/Logout", "/")]
    [InlineData("//example.com", "/")]
    [InlineData("https://example.com", "/")]
    [InlineData(null, "/")]
    [InlineData("/loginseite", "/loginseite")]
    public void Nach_der_Anmeldung_geht_es_auf_diesem_Server_weiter(string? url, string target)
        => Assert.Equal(target, LoginModel.Target(new UrlHelper(new ActionContext(new Microsoft.AspNetCore.Http.DefaultHttpContext(), new Microsoft.AspNetCore.Routing.RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor())), url));
}
