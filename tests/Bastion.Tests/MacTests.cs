using System.Text;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Pages;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public sealed class MacTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("bastion-mac").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private const string Binary = "YnBsaXN0MDDZAQIDBAUGBwgJCgsMDxAREhUWVERhdGFVR3Jvc3NZS2VlcEFsaXZlVUxhYmVsVE5hbWVUUG9ydF8QEFByb2dyYW1Bcmd1bWVudHNZUnVuQXRMb2FkVFdlcnRCAQIT//////////vRDQ5eU3VjY2Vzc2Z1bEV4aXQIXxASZGUuYmVpc3BpZWwuZGllbnN0ZgBQAHIA/ABmAGUAchEfkKITFF8QFy91c3IvbG9jYWwvYmluL2JlaXNwaWVsWC0tZGFlbW9uCSM/+AAAAAAAAAgbICYwNjtAU11iZW5xgIGWo6apw8zNAAAAAAAAAQEAAAAAAAAAFwAAAAAAAAAAAAAAAAAAANY=";

    // ---- plist ----
    [Fact]
    public void PropertyList_ReadsBinary()
    {
        var p = PropertyList.Parse(Convert.FromBase64String(Binary))!;
        Assert.Equal("de.beispiel.dienst", p["Label"]);
        Assert.Equal("Prüfer", p["Name"]);
        Assert.Equal(8080L, p["Port"]);
        Assert.Equal(-5L, p["Gross"]);
        Assert.Equal(1.5, p["Wert"]);
        Assert.Equal(true, p["RunAtLoad"]);
        Assert.Equal(new byte[] { 1, 2 }, p["Data"]);
        Assert.Equal(["/usr/local/bin/beispiel", "--daemon"], (List<object?>)p["ProgramArguments"]!);
        Assert.Equal(false, ((Dictionary<string, object?>)p["KeepAlive"]!)["SuccessfulExit"]);
    }

    private static byte[] Xml(string body) => Encoding.UTF8.GetBytes($"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0"><dict>{body}</dict></plist>
        """);

    [Fact]
    public void PropertyList_ReadsXmlWithoutLoadingTheDtd()
    {
        var p = PropertyList.Parse(Xml("<key>A</key><string>x &amp; y</string><key>B</key><true/><key>C</key><array><integer>3</integer></array>"))!;
        Assert.Equal("x & y", p["A"]);
        Assert.Equal(true, p["B"]);
        Assert.Equal([3L], (List<object?>)p["C"]!);
    }

    [Fact]
    public void PropertyList_BrokenFilesGiveNull()
    {
        var data = Convert.FromBase64String(Binary);
        Assert.Null(PropertyList.Parse([]));
        Assert.Null(PropertyList.Parse("kein plist"u8.ToArray()));
        Assert.Null(PropertyList.Parse(data[..60]));
        // Kein beschädigtes Byte darf eine Ausnahme oder Endlosschleife auslösen.
        for (var i = 8; i < data.Length; i++) { var copy = data.ToArray(); copy[i] = 0xFF; PropertyList.Parse(copy); }
    }

    // ---- Dienste ----
    [Fact]
    public void Services_CombineFileLoadedAndDisabled()
    {
        MacServices.Job J(string label, string body) => MacServices.FromPlist($"/Library/LaunchDaemons/{label}.plist", PropertyList.Parse(Xml($"<key>Label</key><string>{label}</string>{body}")))!;
        var jobs = new[]
        {
            J("com.apple.beispiel", "<key>Program</key><string>/usr/libexec/beispiel</string>"),
            J("de.beispiel.immer", "<key>ProgramArguments</key><array><string>/opt/x/immerd</string></array><key>KeepAlive</key><true/>"),
            J("de.beispiel.aus", "<key>RunAtLoad</key><true/><key>Disabled</key><true/>"),
            J("de.beispiel.wiederan", "<key>RunAtLoad</key><true/><key>Disabled</key><true/>"),
        };
        var list = MacServices.Build(jobs, MacServices.ParseList("PID\tStatus\tLabel\n-\t0\tcom.apple.beispiel\n412\t0\tde.beispiel.immer\n"),
            MacServices.ParseDisabled("disabled services = {\n\t\"de.beispiel.wiederan\" => enabled\n\t\"com.apple.beispiel\" => disabled\n}"));
        Assert.Equal(["de.beispiel.aus:stopped:disabled:0", "de.beispiel.immer:running:auto:412", "de.beispiel.wiederan:stopped:auto:0", "com.apple.beispiel:stopped:disabled:0"],
            list.Select(s => $"{s.Name}:{s.Status}:{s.StartType}:{s.Pid}"));
        Assert.Equal("immerd", list[1].DisplayName);
    }

    [Fact]
    public void Services_OlderSystemsWriteTrueAndFalse()
    {
        var d = MacServices.ParseDisabled("\t\"a\" => true\n\t\"b\" => false\n");
        Assert.True(d["a"]);
        Assert.False(d["b"]);
    }

    [Theory]
    [InlineData("start", true, "kickstart system/x")]
    [InlineData("start", false, "bootstrap system /L/x.plist|kickstart system/x")]
    [InlineData("stop", true, "bootout system/x")]
    [InlineData("restart", true, "kickstart -k system/x")]
    public void Services_Commands(string op, bool loaded, string expected)
        => Assert.Equal(expected, string.Join('|', MacServices.Commands(op, "x", "/L/x.plist", loaded).Select(c => string.Join(' ', c))));

    [Fact]
    public void Services_LabelsAreChecked()
        => Assert.Null(MacServices.FromPlist("/x", new Dictionary<string, object?> { ["Label"] = "a b;rm" }));

    [Fact]
    public async Task Services_AgentCannotStopItself()
        => Assert.False((await ServiceActions.ControlAsync(new Dictionary<string, string> { ["name"] = "de.bastion-rmm.agent", ["op"] = "stop" })).Ok);

    // ---- Software ----
    private void App(string path, string id, string version, string copyright = "")
    {
        Directory.CreateDirectory(Path.Combine(_dir, path, "Contents"));
        File.WriteAllBytes(Path.Combine(_dir, path, "Contents", "Info.plist"),
            Xml($"<key>CFBundleIdentifier</key><string>{id}</string><key>CFBundleShortVersionString</key><string>{version}</string><key>NSHumanReadableCopyright</key><string>{copyright}</string>"));
    }

    [Fact]
    public void Software_AppsAndBrew_WithoutDuplicates()
    {
        App("Applications/Beispiel Browser.app", "de.beispiel.browser", "131.0", "Copyright © 2012-2026 Beispiel GmbH. All rights reserved.");
        App("Applications/Utilities/Werkzeug.app", "com.apple.werkzeug", "2.1");
        App("Users/muster/Applications/Notiz.app", "de.beispiel.notiz", "3");
        Directory.CreateDirectory(Path.Combine(_dir, "Applications/Kaputt.app"));
        Directory.CreateDirectory(Path.Combine(_dir, "brew/Cellar/wget/1.25.0"));
        Directory.CreateDirectory(Path.Combine(_dir, "brew/Caskroom/beispiel-browser/131.0/Beispiel Browser.app"));
        Directory.CreateDirectory(Path.Combine(_dir, "brew/Caskroom/beispiel-browser/.metadata"));
        Directory.CreateDirectory(Path.Combine(_dir, "brew/Caskroom/nur-befehl/2.0"));

        var list = MacSoftware.Collect(Path.Combine(_dir, "Applications"), Path.Combine(_dir, "Users"), [Path.Combine(_dir, "brew"), Path.Combine(_dir, "fehlt")]);
        Assert.Equal(["app|com.apple.werkzeug", "app|de.beispiel.notiz", "brew|wget", "cask|beispiel-browser", "cask|nur-befehl"], list.Select(s => s.Id).Order(StringComparer.Ordinal));
        var browser = list.Single(s => s.Id == "cask|beispiel-browser");
        Assert.Equal(("Beispiel Browser", "131.0", "Beispiel GmbH", "machine"), (browser.Name, browser.Version, browser.Publisher, browser.Scope));
        Assert.Equal("Apple", list.Single(s => s.Name == "Werkzeug").Publisher);
        Assert.Equal(("user", "muster"), (list.Single(s => s.Name == "Notiz").Scope, list.Single(s => s.Name == "Notiz").User));
        Assert.Equal("1.25.0", list.Single(s => s.Name == "wget").Version);
    }

    [Theory]
    [InlineData("Copyright © 2024 Beispiel LLC. All rights reserved.", "Beispiel LLC")]
    [InlineData("© 2010–2025 Muster, Inc.", "Muster, Inc.")]
    [InlineData("Copyright (c) 2026", null)]
    [InlineData(null, null)]
    public void Software_PublisherFromCopyright(string? text, string? expected) => Assert.Equal(expected, MacSoftware.Publisher(text));

    // ---- Herunterfahren ----
    [Theory]
    [InlineData("shutdown  ~                         Tue Dec 22 10:20 \n\nwtmp begins Mon Dec  1 09:00", true)]
    [InlineData("shutdown  ~                         Tue Dec 22 10:12", false)] // zu lange her
    [InlineData("shutdown  ~                         Tue Dec 22 10:18", false)] // vor dem letzten Start
    [InlineData("reboot    ~                         Tue Dec 22 10:20", false)]
    [InlineData("", false)]
    public void Shutdown_FromLoginRecords(string last, bool expected)
        => Assert.Equal(expected, MacShutdown.IsShuttingDown(last, new DateTime(2026, 12, 22, 10, 21, 0), new DateTime(2026, 12, 22, 10, 18, 40)));

    [Fact]
    public void Shutdown_NewYearBelongsToTheOldYear()
        => Assert.True(MacShutdown.IsShuttingDown("shutdown  ~     Thu Dec 31 23:59", new DateTime(2027, 1, 1, 0, 1, 0), null));

    [Fact]
    public void Shutdown_CancelledIsForgotten()
    {
        var s = new MacShutdown.State();
        s.Apply(false, true, false);
        Assert.Equal(ShutdownKind.Restart, s.Kind);
        s.Apply(false, false, true);
        Assert.Null(s.Kind);
        s.Apply(true, false, false);
        s.Apply(false, false, false);
        Assert.Equal(ShutdownKind.Shutdown, s.Kind);
    }

    // ---- Agent als Anwendung ----
    [Fact]
    public void Agent_RegistryEntry_HasNoQuietUninstall()
    {
        var v = InstalledProgram.Values(@"C:\Program Files\BastionRMM\bastion-agent.exe", "0.56.0", new DateTime(2026, 12, 22), 80 * 1024 * 1024);
        Assert.Equal(@"C:\Program Files\BastionRMM", v["InstallLocation"]);
        Assert.Equal("20261222", v["InstallDate"]);
        Assert.Equal(@"C:\Program Files\BastionRMM\bastion-agent.exe,0", v["DisplayIcon"]);
        Assert.Equal(81920, v["EstimatedSize"]);
        Assert.Equal("\"C:\\Program Files\\BastionRMM\\bastion-agent.exe\" uninstall", v["UninstallString"]);
        Assert.DoesNotContain("QuietUninstallString", v.Keys); // sonst ließe er sich über die Software-Liste ohne das Recht dafür entfernen
        Assert.False(InstalledProgram.Entry().CanUninstall);
        Assert.Contains(@"Uninstall\BastionRMM Agent", Bastion.Agent.Uninstall.AgentUninstaller.WindowsScript(@"C:\Program Files\BastionRMM", @"C:\ProgramData\BastionRMM", "x.ps1"));
    }

    // ---- Server ----
    [Theory]
    [InlineData("macos", "Workstation", null, "Mac")]
    [InlineData("linux", null, null, "Linux|Server")]
    [InlineData("linux", "Server", null, "Linux|Server")]
    [InlineData("linux", "Server", "Workstation", "Linux|Workstation")]
    [InlineData("windows", "Server", null, "Server")]
    [InlineData("windows", "Server", "Workstation", "Workstation")]
    public void Assignment_Class(string os, string? type, string? over, string expected) => Assert.Equal(expected, string.Join('|', AssignmentLoader.ClassesOf(os, type, over)));

    [Fact]
    public void Inventory_RunsUntilReported()
    {
        var t = new AgentConnectionTracker();
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        t.InventoryStarted(id, now);
        Assert.Equal(InventoryPhase.None, t.InventoryPhaseOf(id, now)); // nicht verbunden
        t.Connected(id, new FakeCaller());
        Assert.Equal(InventoryPhase.Running, t.InventoryPhaseOf(id, now));
        Assert.Equal(InventoryPhase.None, t.InventoryPhaseOf(id, now + AgentConnectionTracker.InventoryLimit));
        t.InventoryFinished(id, now);
        Assert.Equal(InventoryPhase.None, t.InventoryPhaseOf(id, now));
    }

    [Fact]
    public void Inventory_IsRequested_UntilTheAgentReportsTheStart()
    {
        var (t, id, now, caller) = (new AgentConnectionTracker(), Guid.NewGuid(), DateTimeOffset.UtcNow, new FakeCaller());
        t.Connected(id, caller);
        t.InventoryRequested(id, now);
        Assert.Equal(InventoryPhase.Requested, t.InventoryPhaseOf(id, now));
        t.InventoryStarted(id, now);
        Assert.Equal(InventoryPhase.Running, t.InventoryPhaseOf(id, now));
        t.InventoryFinished(id, now);
        Assert.Equal(InventoryPhase.None, t.InventoryPhaseOf(id, now));

        // Keine Antwort: „Angefordert“ bleibt nicht stehen.
        t.InventoryRequested(id, now);
        Assert.Equal(InventoryPhase.None, t.InventoryPhaseOf(id, now + AgentConnectionTracker.InventoryRequestLimit));

        // Alter Agent ohne Meldung zum Beginn: Das Inventar selbst beendet das Warten.
        t.InventoryRequested(id, now);
        t.InventoryFinished(id, now);
        Assert.Equal(InventoryPhase.None, t.InventoryPhaseOf(id, now));

        // Verbindung weg: Die Anforderung ist verloren und gilt nach dem Verbinden nicht mehr.
        t.InventoryRequested(id, now);
        t.Disconnected(id, caller.ConnectionId);
        t.Connected(id, caller);
        Assert.Equal(InventoryPhase.None, t.InventoryPhaseOf(id, now));
    }

    [Fact]
    public void Inventory_RequestedDuringARun_ComesAfterIt()
    {
        var (t, id, now) = (new AgentConnectionTracker(), Guid.NewGuid(), DateTimeOffset.UtcNow);
        t.Connected(id, new FakeCaller());
        t.InventoryStarted(id, now);
        t.InventoryRequested(id, now);
        Assert.Equal(InventoryPhase.Running, t.InventoryPhaseOf(id, now));
        var later = now + TimeSpan.FromMinutes(3);
        t.InventoryFinished(id, later);
        Assert.Equal(InventoryPhase.Requested, t.InventoryPhaseOf(id, later));
        t.InventoryStarted(id, later);
        t.InventoryFinished(id, later);
        Assert.Equal(InventoryPhase.None, t.InventoryPhaseOf(id, later));
    }

    private sealed class FakeCaller : Microsoft.AspNetCore.SignalR.HubCallerContext
    {
        public override string ConnectionId => "c";
        public override string? UserIdentifier => null;
        public override System.Security.Claims.ClaimsPrincipal? User => null;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override Microsoft.AspNetCore.Http.Features.IFeatureCollection Features => throw new NotSupportedException();
        public override CancellationToken ConnectionAborted => default;
        public override void Abort() { }
    }

    [Fact]
    public void Progress_FindsJobByIdOrNewestForPackage()
    {
        InstallJobDto J(string id, string package, int minute, string status) => new(id, "appupgrade", "Editor", package, "winget", null, "system", status, "Ausgabe " + id, DateTimeOffset.UnixEpoch.AddMinutes(minute), null, null, null);
        var json = System.Text.Json.JsonSerializer.Serialize(new UpdateStateDto(null, null, [], [], null, 0, null, null, false, true, Installs: [J("b", "Muster.Editor", 2, "running"), J("a", "Muster.Editor", 1, "failed"), J("c", "Muster.Anders", 3, "ok")]), System.Text.Json.JsonSerializerOptions.Web);
        Assert.Equal("failed", SoftwareUpdatesModel.FindJob(json, "a", "Muster.Editor", default)!.Status);
        Assert.Equal("Ausgabe b", SoftwareUpdatesModel.FindJob(json, "", "muster.editor", default)!.Output);
        Assert.Null(SoftwareUpdatesModel.FindJob(json, "x", "Muster.Editor", default));
        Assert.Null(SoftwareUpdatesModel.FindJob("{", "a", "Muster.Editor", default));
    }
}
