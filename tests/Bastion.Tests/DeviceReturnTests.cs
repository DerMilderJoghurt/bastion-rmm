using System.Diagnostics;
using System.Text.Json;
using Bastion.Agent;
using Bastion.Agent.Services;
using Bastion.Agent.Uninstall;
using Bastion.Server.Agents;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Bastion.Tests;

/// <summary>Gerät nach Neuinstallation wiedererkennen (ab 0.67.0).</summary>
public class DeviceReturnTests
{
    private static string Net(params string[] macs) => JsonSerializer.Serialize(macs.Select(m => new NetworkAdapterDto("eth", m, [], true)).ToList());
    private static DeviceReturn.Traits T(string host, string? serial = null, params string[] macs) => new(host, serial, macs.Length == 0 ? null : Net(macs));

    [Fact]
    public void ReinstalledDeviceIsRecognisedByEachTrait()
    {
        Assert.Equal(["gleiche Seriennummer", "gleiche MAC-Adresse", "gleicher Name"],
            DeviceReturn.Match(T("PC-01", "5CG1234XYZ", "00:11:22:33:44:55"), T("pc-01", "5cg1234xyz", "00-11-22-33-44-55")));
        Assert.Equal(["gleiche Seriennummer"], DeviceReturn.Match(T("DESKTOP-NEU", "5CG1234XYZ"), T("PC-01", "5CG1234XYZ")));
        Assert.Empty(DeviceReturn.Match(T("PC-01"), T("PC-02")));
    }

    [Fact]
    public void DifferentSerialNumbersMeanDifferentDevices()
        => Assert.Empty(DeviceReturn.Match(T("PC-01", "5CG1234XYZ", "00:11:22:33:44:55"), T("PC-01", "5CG9999ABC", "00:11:22:33:44:55")));

    [Theory]
    [InlineData("To be filled by O.E.M.")]
    [InlineData("Default string")]
    [InlineData("System Serial Number")]
    [InlineData("00000000")]
    [InlineData("0")]
    [InlineData("")]
    public void PlaceholderSerialNumbersDoNotCount(string serial) => Assert.Empty(DeviceReturn.Match(T("A", serial), T("B", serial)));

    [Fact]
    public void VirtualAdaptersDoNotCount() => Assert.Empty(DeviceReturn.Match(T("A", null, "02:42:AC:11:00:02", "00:00:00:00:00:00"), T("B", null, "02:42:AC:11:00:02", "00:00:00:00:00:00")));

    [Fact]
    public void OldCredentialsGoOnlyToTheSameServer()
    {
        var directory = Directory.CreateTempSubdirectory("bastion-test").FullName;
        try
        {
            var store = new AgentStateStore(Options.Create(new AgentOptions { DataDirectory = directory }), NullLogger<AgentStateStore>.Instance);
            Assert.Null(store.LoadPrevious(new Uri("https://rmm.example.de")));
            var id = Guid.NewGuid();
            store.Save(new AgentState(id, "geheim", "https://rmm.example.de/"));
            File.Move(AgentPaths.StateFile(directory), AgentPaths.PreviousStateFile(directory));
            Assert.Equal(new PreviousRegistration(id, "geheim"), store.LoadPrevious(new Uri("https://RMM.example.de")));
            Assert.Null(store.LoadPrevious(new Uri("https://andere.example.de")));
            Assert.Null(store.LoadPrevious(new Uri("https://rmm.example.de:8443")));
            store.ForgetPrevious();
            Assert.Null(store.LoadPrevious(new Uri("https://rmm.example.de")));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void WindowsKeepsTheIdentityOnlyWhenUninstalledOnTheDevice()
    {
        var (install, data) = OperatingSystem.IsWindows() ? (@"C:\Program Files\BastionRMM", @"C:\ProgramData\BastionRMM") : ("/c/Program Files/BastionRMM", "/c/ProgramData/BastionRMM");
        var removed = AgentUninstaller.WindowsScript(install, data);
        Assert.DoesNotContain("previous.json", removed);
        Assert.Contains($"rmdir /s /q \"{data}\"\r\n", removed);
        var local = AgentUninstaller.WindowsScript(install, data, keepIdentity: true);
        Assert.Contains($"move /y \"{data}\\state.json\" \"{data}\\previous.json\"", local);
        Assert.DoesNotContain($"rmdir /s /q \"{data}\"", local);
        Assert.Contains("%%~nxi", local);
        Assert.DoesNotContain("\n", local.Replace("\r\n", ""));
    }

    [Theory]
    [InlineData("linux")]
    [InlineData("macos")]
    public void UninstallScriptLeavesOnlyTheOldCredentials(string os)
    {
        if (OperatingSystem.IsWindows()) return;
        var root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "packaging"))) root = Path.GetDirectoryName(root) ?? throw new DirectoryNotFoundException("packaging");
        var script = File.ReadAllText(Path.Combine(root, "packaging", os, "uninstall.sh"));
        // Nur der Teil für den Datenordner, auf einen Testordner umgelenkt.
        var block = script[script.LastIndexOf("if [ -d \"$data\" ]; then", StringComparison.Ordinal)..script.IndexOf("echo \"Bastion Agent entfernt", StringComparison.Ordinal)];
        var directory = Directory.CreateTempSubdirectory("bastion test").FullName;
        void Run()
        {
            using var p = Process.Start(new ProcessStartInfo("/bin/sh", ["-euc", $"data='{directory}'\n{block}"]))!;
            p.WaitForExit();
            Assert.Equal(0, p.ExitCode);
        }
        try
        {
            File.WriteAllText(Path.Combine(directory, "state.json"), "neu");
            File.WriteAllText(Path.Combine(directory, "previous.json"), "alt");
            File.WriteAllText(Path.Combine(directory, "config.json"), "{}");
            Directory.CreateDirectory(Path.Combine(directory, "tools", "x"));
            Run();
            Assert.Equal(["previous.json"], Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName));
            Assert.Equal("neu", File.ReadAllText(Path.Combine(directory, "previous.json")));
            File.Delete(Path.Combine(directory, "previous.json"));
            Run();
            Assert.False(Directory.Exists(directory));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
