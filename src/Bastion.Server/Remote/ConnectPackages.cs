using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Bastion.Server.Remote;

/// <summary>
/// Pakete von „Bastion Connect“ für Linux (.deb) und macOS (.tar.gz mit Programm), ab 0.53.0. Der Server baut sie beim
/// Herunterladen und legt seine Adresse hinein, damit nichts einzugeben ist. Zusätzliche Programme braucht er dafür nicht.
/// </summary>
public static class ConnectPackages
{
    public const string AppName = "Bastion Connect.app";
    private const UnixFileMode Plain = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private const UnixFileMode Executable = Plain | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    /// <summary>Bekannte Prozessoren, so wie Debian und Go sie nennen.</summary>
    public static readonly IReadOnlyList<string> Architectures = ["amd64", "arm64"];

    /// <param name="claim">Nur aus dem eigenen Profil, siehe <see cref="ConnectClaims"/>.</param>
    internal static byte[] ServerJson(string serverUrl, string? thumbprint, string? claim = null, string? sign = null)
    {
        var json = new Dictionary<string, string> { ["url"] = serverUrl, ["thumbprint"] = thumbprint ?? "" };
        if (claim is not null) json["claim"] = claim;
        // Öffentlicher Schlüssel des Servers (ab 1.24): Damit zeigt er dem Programm, dass ein neues Zertifikat seines ist.
        if (sign is { Length: > 0 }) json["sign"] = sign;
        return JsonSerializer.SerializeToUtf8Bytes(json);
    }

    /// <param name="files">Ordner connect/ im Image: linux/, linux-{arch}/bastion-connect, icon.png.</param>
    public static byte[] Deb(string files, string version, string arch, byte[] serverJson)
    {
        byte[] Read(params string[] path) => File.ReadAllBytes(Path.Combine([files, .. path]));
        var program = Read($"linux-{arch}", "bastion-connect");
        const string lib = "usr/lib/bastion-connect/bastion-connect", doc = "usr/share/doc/bastion-connect/";
        var data = Tar(t =>
        {
            t.Add(lib, program, Executable);
            t.Link("usr/bin/bastion-connect", "../lib/bastion-connect/bastion-connect");
            t.Add("usr/lib/systemd/system/bastion-connect.service", Read("linux", "bastion-connect.service"));
            t.Add("usr/share/applications/bastion-connect.desktop", Read("linux", "bastion-connect.desktop"));
            t.Add("usr/share/bastion-connect/server.json", serverJson);
            t.Add(doc + "copyright", Read("linux", "copyright"));
            t.Add(doc + "inter-LICENSE.txt", Read("inter-LICENSE.txt"));
            t.Add("usr/share/icons/hicolor/256x256/apps/bastion-connect.png", Read("icon.png"));
        });
        var control = $"""
            Package: bastion-connect
            Version: {version}
            Section: net
            Priority: optional
            Architecture: {arch}
            Depends: iproute2
            Recommends: openssh-client, desktop-file-utils, xwayland | xserver-xorg-core, remmina | freerdp3-x11 | krdc | gnome-connections
            Installed-Size: {program.Length / 1024 + 64}
            Maintainer: Bastion RMM <noreply@example.org>
            Description: SSH, RDP und VPN zu Geräten in Bastion
             Öffnet die Verbindungen aus dem Menü „VPN“ von Bastion auf diesem PC.

            """.ReplaceLineEndings("\n");
        var meta = Tar(t =>
        {
            t.Add("control", Encoding.UTF8.GetBytes(control));
            foreach (var script in (string[])["postinst", "prerm", "postrm"]) t.Add(script, Read("linux", script), Executable);
        });
        using var ar = new MemoryStream();
        ar.Write("!<arch>\n"u8);
        Member("debian-binary", "2.0\n"u8.ToArray());
        Member("control.tar.gz", meta);
        Member("data.tar.gz", data);
        return ar.ToArray();

        void Member(string name, byte[] content)
        {
            ar.Write(Encoding.ASCII.GetBytes($"{name,-16}{0,-12}{0,-6}{0,-6}{"100644",-8}{content.Length,-10}`\n"));
            ar.Write(content);
            if (content.Length % 2 != 0) ar.WriteByte((byte)'\n');
        }
    }

    /// <summary>Programm für macOS, entpackt nach /Applications.</summary>
    public static byte[] MacApp(string files, string version, string arch, byte[] serverJson)
    {
        byte[] Read(params string[] path) => File.ReadAllBytes(Path.Combine([files, .. path]));
        return Tar(t =>
        {
            const string contents = AppName + "/Contents/", resources = contents + "Resources/";
            t.Add(contents + "Info.plist", Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Read("macos", "Info.plist")).Replace("@VERSION@", version)));
            t.Add(contents + "MacOS/bastion-connect", Read($"darwin-{arch}", "bastion-connect"), Executable);
            t.Add(resources + "icon.icns", Read("macos", "icon.icns"));
            t.Add(resources + "rmm.bastion.connect.plist", Read("macos", "rmm.bastion.connect.plist"));
            t.Add(resources + "uninstall.sh", Read("macos", "uninstall.sh"), Executable);
            t.Add(resources + "inter-LICENSE.txt", Read("inter-LICENSE.txt"));
            t.Add(resources + "server.json", serverJson);
        });
    }

    /// <summary>Installationsskript für macOS. Der Befehl läuft als root, deshalb gilt der Link nur kurz.</summary>
    /// <param name="system">Ordner unter connect/: linux oder macos.</param>
    public static string Script(string files, string system, string baseUrl, string curlOptions)
        => File.ReadAllText(Path.Combine(files, system, "install.sh")).ReplaceLineEndings("\n").Replace("@CURL@ ", curlOptions).Replace("@URL@", baseUrl);

    /// <param name="setup">Das Setup, wie es unter <paramref name="setupUrl"/> liegt. Das Skript nimmt nur genau diese Datei.</param>
    public static string WindowsScript(string files, string version, string setupUrl, string curlOptions, byte[] setup)
        => File.ReadAllText(Path.Combine(files, "windows", "install.ps1")).ReplaceLineEndings("\r\n").Replace("@VERSION@", version)
            .Replace("@SHA256@", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(setup)))
            .Replace("@DOWNLOAD@", curlOptions == "" ? $"Invoke-WebRequest -UseBasicParsing -Uri '{setupUrl}' -OutFile $bastionSetup"
                : $"& curl.exe -fsSL {curlOptions}-o $bastionSetup '{setupUrl}'");

    /// <summary>Einzeiler für die Konsole auf dem PC.</summary>
    /// <param name="curlOptions">Nur bei einem selbstsignierten Zertifikat gefüllt. Invoke-WebRequest kann es nicht prüfen, das curl aus Windows schon.</param>
    public static string Command(string system, string scriptUrl, string curlOptions) => system switch
    {
        "windows" when curlOptions == "" => Agents.InstallScripts.For("windows", scriptUrl).Plain,
        "windows" => $"curl.exe -fsSL {curlOptions}'{scriptUrl}' | Out-String | iex",
        _ => $"curl -fsSL {curlOptions}'{scriptUrl}' | sudo sh",
    };

    private static byte[] Tar(Action<TarBuilder> fill)
    {
        using var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionLevel.Optimal, leaveOpen: true))
        using (var tar = new TarWriter(gzip, TarEntryFormat.Gnu))
            fill(new TarBuilder(tar));
        return stream.ToArray();
    }

    private sealed class TarBuilder(TarWriter tar)
    {
        private readonly HashSet<string> _directories = [];
        private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;

        public void Add(string path, byte[] content, UnixFileMode mode = Plain)
        {
            using var data = new MemoryStream(content);
            Write(new GnuTarEntry(TarEntryType.RegularFile, "./" + path) { DataStream = data, Mode = mode }, path);
        }

        public void Link(string path, string target) => Write(new GnuTarEntry(TarEntryType.SymbolicLink, "./" + path) { LinkName = target, Mode = Executable }, path);

        private void Write(GnuTarEntry entry, string path)
        {
            for (var i = path.IndexOf('/'); i > 0; i = path.IndexOf('/', i + 1))
                if (_directories.Add(path[..i])) Write(new GnuTarEntry(TarEntryType.Directory, "./" + path[..i] + "/") { Mode = Executable }, "");
            entry.ModificationTime = _now;
            (entry.UserName, entry.GroupName) = ("root", "root");
            tar.WriteEntry(entry);
        }
    }
}
