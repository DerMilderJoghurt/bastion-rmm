using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Bastion.Agent.Channels;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Remote;

namespace Bastion.Tests;

/// <summary>„Bastion Connect“ für Linux (.deb) und macOS (.tar.gz), ab 0.53.0.</summary>
public class ConnectPackageTests : IDisposable
{
    private readonly string _files = Directory.CreateTempSubdirectory("connect-").FullName;

    public ConnectPackageTests()
    {
        var source = Path.Combine(Root(), "src", "Bastion.Connect");
        foreach (var system in (string[])["linux", "macos", "windows"])
            foreach (var file in Directory.GetFiles(Path.Combine(source, system))) Copy(file, system, Path.GetFileName(file));
        Copy(Path.Combine(source, "assets", "inter-LICENSE.txt"), "inter-LICENSE.txt");
        Copy(Path.Combine(source, "winres", "icon256.png"), "icon.png");
        foreach (var program in (string[])["linux-amd64", "darwin-arm64"])
        {
            Directory.CreateDirectory(Path.Combine(_files, program));
            File.WriteAllText(Path.Combine(_files, program, "bastion-connect"), "programm");
        }
    }

    public void Dispose() => Directory.Delete(_files, true);

    private void Copy(string from, params string[] to)
    {
        var target = Path.Combine([_files, .. to]);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(from, target);
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "BastionRmm.slnx"))) dir = dir.Parent;
        return dir.FullName;
    }

    private static Dictionary<string, (UnixFileMode Mode, string Text)> Untar(byte[] archive)
    {
        using var tar = new TarReader(new GZipStream(new MemoryStream(archive), CompressionMode.Decompress));
        var result = new Dictionary<string, (UnixFileMode, string)>();
        while (tar.GetNextEntry(copyData: true) is { } e)
            result[e.Name] = (e.Mode, e.DataStream is { } d ? new StreamReader(d).ReadToEnd() : e.LinkName);
        return result;
    }

    /// <summary>ar: je Teil 60 Zeichen Kopf, Inhalt auf gerade Länge aufgefüllt.</summary>
    private static Dictionary<string, byte[]> Unar(byte[] deb)
    {
        Assert.Equal("!<arch>\n", Encoding.ASCII.GetString(deb, 0, 8));
        var parts = new Dictionary<string, byte[]>();
        for (var at = 8; at < deb.Length;)
        {
            var head = Encoding.ASCII.GetString(deb, at, 60);
            Assert.EndsWith("`\n", head);
            var size = int.Parse(head[48..58]);
            parts[head[..16].Trim()] = deb[(at + 60)..(at + 60 + size)];
            at += 60 + size + size % 2;
        }
        return parts;
    }

    [Fact]
    public void Deb_carries_program_service_and_server()
    {
        var parts = Unar(ConnectPackages.Deb(_files, "1.2.3", "amd64", ConnectPackages.ServerJson("https://rmm.example.org", "ab12")));
        Assert.Equal(["debian-binary", "control.tar.gz", "data.tar.gz"], parts.Keys); // Reihenfolge ist vorgeschrieben
        Assert.Equal("2.0\n", Encoding.ASCII.GetString(parts["debian-binary"]));

        var control = Untar(parts["control.tar.gz"]);
        Assert.Contains("Version: 1.2.3\n", control["./control"].Text);
        Assert.Contains("Architecture: amd64\n", control["./control"].Text);
        Assert.DoesNotContain("\r", control["./control"].Text);
        foreach (var script in (string[])["./postinst", "./prerm", "./postrm"])
        {
            Assert.True(control[script].Mode.HasFlag(UnixFileMode.UserExecute));
            Assert.StartsWith("#!/bin/sh\n", control[script].Text);
        }

        var data = Untar(parts["data.tar.gz"]);
        Assert.Equal("programm", data["./usr/lib/bastion-connect/bastion-connect"].Text);
        Assert.True(data["./usr/lib/bastion-connect/bastion-connect"].Mode.HasFlag(UnixFileMode.OtherExecute));
        Assert.Equal("../lib/bastion-connect/bastion-connect", data["./usr/bin/bastion-connect"].Text);
        Assert.Contains("MimeType=x-scheme-handler/bastion-connect;", data["./usr/share/applications/bastion-connect.desktop"].Text);
        using var server = JsonDocument.Parse(data["./usr/share/bastion-connect/server.json"].Text);
        Assert.Equal("https://rmm.example.org", server.RootElement.GetProperty("url").GetString());
        Assert.Equal("ab12", server.RootElement.GetProperty("thumbprint").GetString());
    }

    [Fact]
    public void Mac_archive_is_a_complete_app()
    {
        var app = Untar(ConnectPackages.MacApp(_files, "1.2.3", "arm64", ConnectPackages.ServerJson("https://rmm.example.org", null)));
        const string contents = "./Bastion Connect.app/Contents/";
        Assert.Contains("<string>1.2.3</string>", app[contents + "Info.plist"].Text);
        Assert.DoesNotContain("@", app[contents + "Info.plist"].Text);
        Assert.True(app[contents + "MacOS/bastion-connect"].Mode.HasFlag(UnixFileMode.OtherExecute));
        Assert.Contains(contents + "Resources/icon.icns", app.Keys);
        Assert.Contains("https://rmm.example.org", app[contents + "Resources/server.json"].Text);
    }

    [Theory]
    [InlineData("", "curl -fsSL -o ")]
    [InlineData("-k --pinnedpubkey 'sha256//abc=' ", "curl -fsSL -k --pinnedpubkey 'sha256//abc=' -o ")]
    public void Mac_script_is_filled_in(string options, string expected)
    {
        var script = ConnectPackages.Script(_files, "macos", "https://rmm.example.org/connect/setup/x", options);
        Assert.Contains(expected, script);
        Assert.Contains("\"https://rmm.example.org/connect/setup/x/macos-$arch.tar.gz\"", script);
        Assert.DoesNotContain("@URL@", script);
        Assert.DoesNotContain("@CURL@", script);
    }

    [Theory]
    [InlineData("windows", "x64", "0.51.0", true)]
    [InlineData("windows", "arm64", "0.52.0", false)]
    [InlineData("linux", "x64", "0.51.0", false)]
    [InlineData("linux", "arm64", "0.52.0", true)]
    [InlineData("macos", "arm64", "0.52.0", true)]
    public void Which_agents_can_open_connections(string platform, string arch, string version, bool expected)
        => Assert.Equal(expected, ConnectLauncher.CanBeOwnComputer(new AgentEntity { OsPlatform = platform, Architecture = arch, AgentVersion = version, DeviceType = "Workstation", HealthJson = HealthStore.Serialize(new Bastion.Shared.Contracts.AgentHealthDto(null, null, null, null, Desktop: true)) }));

    [Fact]
    public void Desktop_entry_quotes_the_program()
    {
        var entry = UnixLinks.DesktopEntry("/opt/bastion-agent/tools/connect/1.2.0-ab/bastion-connect");
        Assert.StartsWith("[Desktop Entry]\n", entry);
        Assert.Contains("\nExec=\"/opt/bastion-agent/tools/connect/1.2.0-ab/bastion-connect\" agent-link %u\n", entry);
        Assert.Contains("\nMimeType=x-scheme-handler/bastion-connect;\n", entry);
    }

    [Fact]
    public void SkriptFuerWindowsNimmtNurDiesesSetup()
    {
        var script = ConnectPackages.WindowsScript(_files, "1.9.0", "https://rmm.example.org/setup", "", "setup"u8.ToArray());
        Assert.DoesNotContain("@VERSION@", script);
        Assert.DoesNotContain("@DOWNLOAD@", script);
        Assert.Contains(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("setup"u8)), script);
        Assert.Contains("Invoke-WebRequest -UseBasicParsing -Uri 'https://rmm.example.org/setup'", script);
        Assert.Contains("curl.exe -fsSL -k ", ConnectPackages.WindowsScript(_files, "1.9.0", "https://rmm.example.org/setup", "-k ", []));
    }

    [Fact]
    public void BefehlJeSystem()
    {
        Assert.Equal("curl -fsSL 'https://rmm.example.org/x' | sudo sh", ConnectPackages.Command("linux", "https://rmm.example.org/x", ""));
        Assert.Contains("https://rmm.example.org/x", ConnectPackages.Command("windows", "https://rmm.example.org/x", ""));
        Assert.StartsWith("curl.exe -fsSL -k ", ConnectPackages.Command("windows", "https://rmm.example.org/x", "-k "));
    }
}
