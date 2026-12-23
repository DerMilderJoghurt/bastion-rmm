using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.Versioning;
using Bastion.Agent.Channels;
using Bastion.Agent.Interface;
using Bastion.Agent.Updates;

namespace Bastion.Agent.Remote.Mac;

/// <summary>
/// Startet den Helfer bei dem Benutzer, der am Mac arbeitet (ab 0.61.0). macOS merkt sich Freigaben für das Programm, das die
/// Aufnahme verantwortet. Das ist „Bastion Fernwartung.app“, ein kleines Startprogramm, das sich mit Agent-Updates nicht
/// ändert. Sonst wären die Freigaben nach jedem Update weg.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class MacLauncher(ILogger<MacLauncher> logger) : IHelperLauncher
{
    internal const string AppName = "Bastion Fernwartung.app";
    private const string Folder = "/usr/local/bastion-agent", App = Folder + "/" + AppName, Natives = Folder + "/native";
    private readonly Lock _gate = new();
    private bool _unpacked;

    public IHelperProcess Launch(string pipeName, uint? sessionId = null, bool background = false)
    {
        if (MacConsole.User() is not { } uid) throw new NobodyThereException();
        lock (_gate) Prepare();
        using var open = Process.Start(new ProcessStartInfo("/bin/launchctl",
            ["asuser", uid.ToString(), "/usr/bin/sudo", "-n", "-u", $"#{uid}", "/usr/bin/open", "-n", "-g", App, "--args", "--pipe", pipeName]) { RedirectStandardError = true })!;
        var error = open.StandardError.ReadToEndAsync();
        if (open.WaitForExit(15_000) && open.ExitCode != 0) throw new InvalidOperationException($"„Bastion Fernwartung“ startet nicht: {error.Result.Trim()}");
        return new MacHelper();
    }

    /// <summary>Legt das Startprogramm an seinen festen Platz. Ersetzt wird es nur, wenn es selbst eine neue Version hat.</summary>
    private void Prepare()
    {
        var program = AgentToolPaths.Find("connect", OwnComputer.ProgramFile);
        var source = program is null ? null : Path.Combine(program[..program.IndexOf(OwnComputer.ProgramFile, StringComparison.Ordinal)], AppName);
        var (have, wanted) = (VersionOf(App), source is null ? null : VersionOf(source));
        if (have is null && wanted is null) throw new InvalidOperationException("Der Mac lädt gerade noch „Bastion Connect“, das gehört zur Fernwartung. Bitte in ein paar Minuten noch einmal versuchen.");
        if (wanted is not null && wanted != have)
        {
            if (Directory.Exists(App)) Directory.Delete(App, true);
            Run("/bin/cp", "-R", source!, App);
            Run("/usr/sbin/chown", "-R", "root:wheel", App);
            Run("/usr/bin/xattr", "-cr", App);
            // Kostenlose Signatur ohne Zertifikat: An ihr erkennt macOS das Programm wieder. „runtime“ hält fremden Code draußen.
            Run("/usr/bin/codesign", "--force", "--options", "runtime", "--sign", "-", App);
            logger.LogInformation("Startprogramm der Fernwartung {Version} eingerichtet", wanted);
        }
        if (_unpacked) return;
        _unpacked = true;
        // Die mitgelieferten Bibliotheken packt der Agent selbst aus, in einen Ordner, in den der Benutzer nicht schreiben kann.
        if (Directory.Exists(Natives)) Directory.Delete(Natives, true); // Reste einer älteren Version
        var unpack = new ProcessStartInfo(Environment.ProcessPath!, [DesktopHelper.Command, MacPermissions.CheckArgument]);
        unpack.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Natives;
        using (var p = Process.Start(unpack)!) p.WaitForExit(30_000);
        if (Directory.Exists(Natives)) Run("/bin/chmod", "-R", "go=rX", Natives);
    }

    private static Version? VersionOf(string app)
    {
        var info = Path.Combine(app, "Contents/Info.plist");
        return File.Exists(info) ? UnixLinks.VersionOf(File.ReadAllText(info)) : null;
    }

    private void Run(string file, params string[] args)
    {
        using var p = Process.Start(new ProcessStartInfo(file, args) { RedirectStandardError = true })!;
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) logger.LogWarning("{Program}: {Message}", Path.GetFileName(file), error.Trim());
    }

    /// <summary>Socket, den nur dieser Benutzer öffnen kann.</summary>
    internal static Socket Listen(string pipeName, uint uid)
    {
        var name = pipeName + ".sock";
        var socket = UnixLinks.Listen(name);
        var path = UnixLinks.PathOf(name);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        if (MacNative.chown(path, uid, 0) != 0) throw new IOException("Der Socket für den Helfer ließ sich nicht übergeben.");
        return socket;
    }

    /// <summary>Auch der Benutzer selbst soll sich nicht als Helfer ausgeben können: Am anderen Ende muss der Agent sitzen.</summary>
    internal static int? HelperAt(Socket socket, uint uid)
    {
        var buffer = new byte[4];
        if (Channels.HelperSession.UserOf(socket) != uid || socket.GetRawSocketOption(0, 2 /* LOCAL_PEERPID */, buffer) != 4) return null;
        var pid = BitConverter.ToInt32(buffer);
        return MacNative.PathOf(pid) == Environment.ProcessPath ? pid : null;
    }

    /// <summary>Seite des Helfers: Nur mit dem Agent reden, der als root läuft.</summary>
    internal static Stream Connect(string pipeName)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Connect(new UnixDomainSocketEndPoint(UnixLinks.PathOf(pipeName + ".sock")));
        if (Channels.HelperSession.UserOf(socket) != 0) throw new InvalidOperationException("Am anderen Ende sitzt nicht der Bastion-Agent.");
        return new NetworkStream(socket, ownsSocket: true);
    }
}

/// <summary>Am Anmeldefenster kann der Agent nichts zeigen: macOS lässt dort nur eigene Programme an den Bildschirm.</summary>
internal sealed class NobodyThereException() : InvalidOperationException("Am Mac ist gerade niemand angemeldet. Sobald sich jemand anmeldet, geht es hier von allein weiter.");

/// <summary>Der Helfer hängt am Startprogramm, nicht am Agent. Seine Nummer ist erst bekannt, wenn er sich meldet.</summary>
[SupportedOSPlatform("macos")]
internal sealed class MacHelper : IHelperProcess
{
    public int ProcessId { get; set; }
    public bool WantsRestart { get; set; }
    private bool Running => ProcessId > 0 && MacNative.kill(ProcessId, 0) == 0;
    public void Kill() { if (Running && MacNative.PathOf(ProcessId) == Environment.ProcessPath) _ = MacNative.kill(ProcessId, 9); }

    public async Task<bool> WaitForExitAsync(TimeSpan timeout)
    {
        for (var end = DateTime.UtcNow + timeout; Running; await Task.Delay(100))
            if (DateTime.UtcNow > end) return false;
        return true;
    }

    public void Dispose() { }
}
